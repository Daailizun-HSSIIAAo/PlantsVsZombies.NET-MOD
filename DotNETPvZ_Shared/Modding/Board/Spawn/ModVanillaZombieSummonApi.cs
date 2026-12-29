// ============================================================================
// 原版僵尸召唤扩展 API：在原有 ModZombieElitePolicy 三态之外，允许召唤方指定
// 「精英怪库（候选原型 Id 列表）」「每个候选的权重」「成为精英的概率」。
// 典型用法（例如法术“僵尸闹市”必召唤精英2）：
//   var options = new ModVanillaZombieSpawnOptions { EliteChance = 1f };
//   options.AddElite("magic_edition:normal_zombie_elite2", 1f);
//   ModContentRegistry.SpawnVanillaZombieAt(board, row, x, (int)ZombieType.ZOMBIE_NORMAL, options);
// 命中精英时，宿主在广播 ZombieAdded / elite_waves PostSpawnHooks 之前就套用好选中的精英原型，
// 因此该实例仍会正常触发出怪后处理（例如魔法版为精英抽取并绑定法术）。
// ============================================================================
using System;
using System.Collections.Generic;

namespace Lawn.Modding
{
	/// <summary>原版僵尸召唤的精英候选：可用数字原型 Id 或内容 Id（如 magic_edition:normal_zombie_elite2）+ 权重指定。</summary>
	public sealed class ModVanillaZombieEliteEntry
	{
		/// <summary>已解析的数字原型 Id；&gt;0 时只使用该 Id（无效也不会回退到 <see cref="ArchetypeKey"/>）。</summary>
		public int ArchetypeId;
		/// <summary>内容 Id（owner:local 或本地名），ArchetypeId&lt;=0 时按此解析。</summary>
		public string ArchetypeKey = string.Empty;
		/// <summary>权重（&gt;0 才参与加权随机；非有限/非正数忽略）。</summary>
		public float Weight = 1f;

		public ModVanillaZombieEliteEntry() { }
		public ModVanillaZombieEliteEntry(int theArchetypeId, float theWeight = 1f) { this.ArchetypeId = theArchetypeId; this.Weight = theWeight; }
		public ModVanillaZombieEliteEntry(string theArchetypeKey, float theWeight = 1f) { this.ArchetypeKey = theArchetypeKey ?? string.Empty; this.Weight = theWeight; }
	}

	/// <summary>原版僵尸召唤选项：精英库、权重、精英概率。</summary>
	public sealed class ModVanillaZombieSpawnOptions
	{
		/// <summary>精英库为空时回退使用的旧三态策略（默认 MayBeElite 沿用 elite_waves 当前规则）。</summary>
		public ModZombieElitePolicy ElitePolicy = ModZombieElitePolicy.MayBeElite;
		/// <summary>自定义精英怪库；非空时启用本选项的 EliteChance + 权重随机。</summary>
		public List<ModVanillaZombieEliteEntry> ElitePool = new List<ModVanillaZombieEliteEntry>();
		/// <summary>成为精英的概率：&lt;=0 或 NaN 必为非精英；&gt;=1 必定进入精英抽取（候选全部无效时仍会保持非精英）；(0,1) 按该概率判定（失败保持非精英）。仅在精英库非空时生效。</summary>
		public float EliteChance = 1f;
		/// <summary>可选随机源（返回 [0,1) 的均匀随机数）；null 使用宿主内置随机。自检/确定性脚本可注入序列。</summary>
		public Func<double> NextUnit;

		public ModVanillaZombieSpawnOptions AddElite(int theArchetypeId, float theWeight = 1f)
		{
			this.ElitePool.Add(new ModVanillaZombieEliteEntry(theArchetypeId, theWeight));
			return this;
		}

		public ModVanillaZombieSpawnOptions AddElite(string theArchetypeKey, float theWeight = 1f)
		{
			this.ElitePool.Add(new ModVanillaZombieEliteEntry(theArchetypeKey, theWeight));
			return this;
		}

		public ModVanillaZombieSpawnOptions ClearElitePool()
		{
			this.ElitePool.Clear();
			return this;
		}
	}

	/// <summary>原版僵尸召唤扩展 API 的纯选择逻辑（可单独调用/自检，不依赖棋盘）。</summary>
	public static class ModVanillaZombieSummonApi
	{
		private static readonly object sRngGate = new object();
		private static readonly Random sRng = new Random();

		/// <summary>
		/// 一步生成指定的原型/精英：自动按该原型的基础僵尸类型构造“单项精英库（权重1）+ 100%概率”的原生召唤选项，
		/// 复用 <see cref="TryPickEliteArchetype"/> 与 SpawnVanillaZombieAt(options) 的事件前强制套用流程，不会被默认精英表随机替换。
		/// 棋盘/原型无效、未激活或基础类型不合法时返回 null。
		/// </summary>
		public static object SpawnEliteArchetypeAt(object theBoard, int theRow, int thePixelX, int theArchetypeId)
		{
			ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(theArchetypeId);
			if (def == null || !def.IsActive) return null;
			ModVanillaZombieSpawnOptions options = new ModVanillaZombieSpawnOptions { EliteChance = 1f };
			options.AddElite(theArchetypeId, 1f);
			return ModContentRegistry.SpawnVanillaZombieAt(theBoard, theRow, thePixelX, def.BaseZombieType, options);
		}

		/// <summary>按稳定内容 Id（owner:local）一步生成指定原型/精英；语义同数字 Id 重载。</summary>
		public static object SpawnEliteArchetypeAt(object theBoard, int theRow, int thePixelX, string theArchetypeKey)
		{
			int id = ModContentRegistry.GetZombieArchetypeId(theArchetypeKey);
			return id > 0 ? SpawnEliteArchetypeAt(theBoard, theRow, thePixelX, id) : null;
		}

		/// <summary>
		/// 按选项掷精英概率并从精英库按权重选出 1 个可用原型 Id。
		/// 返回 false 表示本次保持非精英：概率未命中、精英库为空、候选原型不存在/未激活/基础类型不符/权重非法等。
		/// 概率判定成功但所有候选都无效时返回 false（不会退化为其它精英）。
		/// </summary>
		public static bool TryPickEliteArchetype(ModVanillaZombieSpawnOptions theOptions, int theZombieType, out int theArchetypeId)
		{
			theArchetypeId = 0;
			if (theOptions == null || theOptions.ElitePool == null || theOptions.ElitePool.Count == 0) return false;
			float chance = theOptions.EliteChance;
			if (float.IsNaN(chance) || chance <= 0f) return false;
			if (chance < 1f)
			{
				double u = NextUnit(theOptions);
				if (u < 0.0 || u >= (double)chance) return false;
			}

			List<KeyValuePair<int, double>> candidates = new List<KeyValuePair<int, double>>();
			double totalWeight = 0.0;
			for (int i = 0; i < theOptions.ElitePool.Count; i++)
			{
				ModVanillaZombieEliteEntry entry = theOptions.ElitePool[i];
				if (entry == null) continue;
				float w = entry.Weight;
				if (float.IsNaN(w) || float.IsInfinity(w) || w <= 0f) continue;
				int id = entry.ArchetypeId > 0 ? entry.ArchetypeId : ModContentRegistry.GetZombieArchetypeId(entry.ArchetypeKey);
				if (id <= 0) continue;
				ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(id);
				if (def == null || !def.IsActive) continue;
				// 只允许最终基础类型与本次召唤的原版僵尸类型一致的精英候选。
				int baseType;
				try { baseType = ModContentRegistry.GetZombieSpawnBaseType(id); } catch { baseType = def.BaseZombieType; }
				if (baseType != theZombieType) continue;
				candidates.Add(new KeyValuePair<int, double>(id, (double)w));
				totalWeight += (double)w;
				if (double.IsInfinity(totalWeight)) totalWeight = double.MaxValue;
			}
			if (candidates.Count == 0 || totalWeight <= 0.0) return false;

			double roll = NextUnit(theOptions) * totalWeight;
			if (roll < 0.0) roll = 0.0;
			double cumulative = 0.0;
			for (int i = 0; i < candidates.Count; i++)
			{
				cumulative += candidates[i].Value;
				if (roll < cumulative) { theArchetypeId = candidates[i].Key; return true; }
			}
			theArchetypeId = candidates[candidates.Count - 1].Key;
			return true;
		}

		private static double NextUnit(ModVanillaZombieSpawnOptions theOptions)
		{
			if (theOptions != null && theOptions.NextUnit != null)
			{
				try { return theOptions.NextUnit(); } catch { return 1.0; }
			}
			lock (sRngGate) return sRng.NextDouble();
		}
	}
}
