// ============================================================================
// 通用僵尸状态效果系统（P2-15）：数据定义 + 运行实例 + 统一 tick 管线。
// 支持持续时间、Refresh/Extend/Stack 叠加、速度倍率(含眩晕/加速)、周期伤害(毒/燃烧)、
// 原版冰冻减速兼容、临时着色。状态由 MOD 注册具体内容（API 本身不内置任何毒/燃烧内容）。
// 状态为对局内临时效果，不写入原版存档。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Sexy;
using Sexy.TodLib;

namespace Lawn.Modding
{
	public enum ModStatusStackMode
	{
		Refresh = 0,
		Extend = 1,
		Stack = 2
	}

	public sealed class ModStatusDefinition
	{
		public string OwnerId = string.Empty;
		public bool IsActive { get; internal set; }
		public string Id = string.Empty;
		public string Name = string.Empty;
		public int DurationTicks = 100;
		public int MaxStacks = 1;
		public ModStatusStackMode StackMode = ModStatusStackMode.Refresh;
		/// <summary>速度倍率(1=原速, 0.5=减速一半, 0=眩晕禁止更新, &gt;1 加速；支持小数累积到逻辑帧)。</summary>
		public float SpeedMultiplier = 1f;
		/// <summary>每次周期伤害值（按层数相乘）；0=无持续伤害。</summary>
		public int DamagePerTick;
		/// <summary>周期伤害间隔 tick；&lt;=0 时有 DamagePerTick 则默认 50。</summary>
		public int TickIntervalTicks;
		/// <summary>是否同时维持原版冰冻减速/动画（mChilledCounter）。</summary>
		public bool ApplyChill;
		/// <summary>着色（255,255,255=不着色）。</summary>
		public int TintR = 255;
		public int TintG = 255;
		public int TintB = 255;
		public bool HasTint { get { return this.TintR != 255 || this.TintG != 255 || this.TintB != 255; } }
	}

	public sealed class ModStatusInstance
	{
		public string StatusId;
		public ModStatusDefinition Definition;
		public int RemainingTicks;
		public int Stacks;
		public int NextTickIn;
	}

	public static class ModStatusRegistry
	{
		private sealed class Runtime
		{
			internal readonly List<ModStatusInstance> Active = new List<ModStatusInstance>();
			internal double SpeedCredit;
			internal bool TintApplied;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, ModStatusDefinition> sDefs = new Dictionary<string, ModStatusDefinition>(StringComparer.OrdinalIgnoreCase);
		private static readonly ConditionalWeakTable<Zombie, Runtime> sRuntime = new ConditionalWeakTable<Zombie, Runtime>();

		public static ModStatusDefinition RegisterStatus(ModStatusDefinition theDef)
		{
			if (theDef == null || string.IsNullOrEmpty(theDef.Id)) throw new ArgumentException("状态定义与 Id 不能为空");
			if (theDef.DurationTicks <= 0) throw new ArgumentException("状态 DurationTicks 必须 > 0");
			if (theDef.MaxStacks < 1) theDef.MaxStacks = 1;
			if (float.IsNaN(theDef.SpeedMultiplier) || float.IsInfinity(theDef.SpeedMultiplier) || theDef.SpeedMultiplier < 0f) throw new ArgumentException("状态 SpeedMultiplier 必须为非负有限数");
			if (theDef.DamagePerTick < 0) throw new ArgumentException("状态 DamagePerTick 不能为负");
			if (theDef.DamagePerTick > 0 && theDef.TickIntervalTicks <= 0) theDef.TickIntervalTicks = 50;
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				ModStatusDefinition old;
				if (sDefs.TryGetValue(theDef.Id, out old) && old != null && !string.IsNullOrEmpty(old.OwnerId) && !string.Equals(old.OwnerId, owner, StringComparison.OrdinalIgnoreCase) && !string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("状态 Id 冲突: " + theDef.Id + " 已属于 MOD " + old.OwnerId + "，拒绝 " + owner + " 覆盖");
				theDef.OwnerId = owner; theDef.IsActive = true;
				sDefs[theDef.Id] = theDef;
				Console.WriteLine("[mod_status] 注册状态 " + theDef.Id + " (" + theDef.Name + ") -> 持续=" + theDef.DurationTicks + " 速度=" + theDef.SpeedMultiplier + " 周期伤害=" + theDef.DamagePerTick + "/" + theDef.TickIntervalTicks);
				return theDef;
			}
		}

		public static bool TryGetStatusDefinition(string theId, out ModStatusDefinition theDef)
		{
			theDef = null;
			if (string.IsNullOrEmpty(theId)) return false;
			lock (sLock) { return sDefs.TryGetValue(theId, out theDef) && theDef != null && theDef.IsActive; }
		}

		public static ModStatusDefinition GetStatusDefinition(string theId)
		{
			ModStatusDefinition d; return TryGetStatusDefinition(theId, out d) ? d : null;
		}

		public static ModStatusDefinition[] GetStatusDefinitions()
		{
			lock (sLock) { return sDefs.Values.Where(d => d != null && d.IsActive).OrderBy(d => d.Id).ToArray(); }
		}

		public static bool UnregisterStatus(string theId)
		{
			lock (sLock)
			{
				ModStatusDefinition d;
				if (!sDefs.TryGetValue(theId, out d) || d == null) return false;
				d.IsActive = false; sDefs.Remove(theId);
				Console.WriteLine("[mod_status] 注销状态 " + theId);
				return true;
			}
		}

		public static int UnregisterStatusesByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			List<string> ids;
			lock (sLock) { ids = sDefs.Where(kv => kv.Value != null && string.Equals(kv.Value.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList(); }
			int n = 0;
			foreach (string id in ids) if (UnregisterStatus(id)) n++;
			return n;
		}

		/// <summary>对僵尸施加状态；durationTicks&lt;=0 使用定义默认持续时间。返回是否成功施加。</summary>
		public static bool ApplyStatus(object theZombie, string theStatusId, int theDurationTicks = -1, int theStacks = 1, object theSource = null)
		{
			Zombie z = theZombie as Zombie;
			if (z == null || z.mDead) return false;
			ModStatusDefinition def;
			if (!TryGetStatusDefinition(theStatusId, out def)) return false;
			int duration = theDurationTicks > 0 ? theDurationTicks : def.DurationTicks;
			int addStacks = Math.Max(1, theStacks);
			Runtime rt = sRuntime.GetOrCreateValue(z);
			ModStatusInstance inst = rt.Active.FirstOrDefault(i => string.Equals(i.StatusId, def.Id, StringComparison.OrdinalIgnoreCase));
			if (inst == null)
			{
				inst = new ModStatusInstance();
				inst.StatusId = def.Id; inst.Definition = def; inst.RemainingTicks = duration; inst.Stacks = Math.Min(def.MaxStacks, addStacks);
				inst.NextTickIn = def.TickIntervalTicks > 0 ? def.TickIntervalTicks : 0;
				rt.Active.Add(inst);
			}
			else
			{
				inst.Definition = def;
				if (def.StackMode == ModStatusStackMode.Refresh)
				{
					inst.RemainingTicks = duration; inst.Stacks = Math.Min(def.MaxStacks, addStacks);
				}
				else if (def.StackMode == ModStatusStackMode.Extend)
				{
					inst.RemainingTicks = Math.Min(duration * 10, inst.RemainingTicks + duration);
					inst.Stacks = Math.Min(def.MaxStacks, Math.Max(inst.Stacks, addStacks));
				}
				else
				{
					inst.Stacks = Math.Min(def.MaxStacks, inst.Stacks + addStacks);
					inst.RemainingTicks = Math.Max(inst.RemainingTicks, duration);
				}
			}
			return true;
		}

		public static bool RemoveStatus(object theZombie, string theStatusId)
		{
			Zombie z = theZombie as Zombie;
			Runtime rt;
			if (z == null || string.IsNullOrEmpty(theStatusId) || !sRuntime.TryGetValue(z, out rt)) return false;
			int removed = rt.Active.RemoveAll(i => string.Equals(i.StatusId, theStatusId, StringComparison.OrdinalIgnoreCase));
			if (removed > 0 && !rt.Active.Any(i => i.Definition != null && i.Definition.HasTint)) ResetTint(z, rt);
			return removed > 0;
		}

		public static bool HasStatus(object theZombie, string theStatusId)
		{
			Zombie z = theZombie as Zombie; Runtime rt;
			return z != null && !string.IsNullOrEmpty(theStatusId) && sRuntime.TryGetValue(z, out rt) && rt.Active.Any(i => string.Equals(i.StatusId, theStatusId, StringComparison.OrdinalIgnoreCase));
		}

		public static int GetStatusStacks(object theZombie, string theStatusId)
		{
			Zombie z = theZombie as Zombie; Runtime rt;
			if (z == null || string.IsNullOrEmpty(theStatusId) || !sRuntime.TryGetValue(z, out rt)) return 0;
			ModStatusInstance i = rt.Active.FirstOrDefault(x => string.Equals(x.StatusId, theStatusId, StringComparison.OrdinalIgnoreCase));
			return i != null ? i.Stacks : 0;
		}

		public static int GetStatusRemainingTicks(object theZombie, string theStatusId)
		{
			Zombie z = theZombie as Zombie; Runtime rt;
			if (z == null || string.IsNullOrEmpty(theStatusId) || !sRuntime.TryGetValue(z, out rt)) return 0;
			ModStatusInstance i = rt.Active.FirstOrDefault(x => string.Equals(x.StatusId, theStatusId, StringComparison.OrdinalIgnoreCase));
			return i != null ? i.RemainingTicks : 0;
		}

		public static string[] GetActiveStatusIds(object theZombie)
		{
			Zombie z = theZombie as Zombie; Runtime rt;
			if (z == null || !sRuntime.TryGetValue(z, out rt) || rt.Active.Count == 0) return new string[0];
			return rt.Active.Select(i => i.StatusId).ToArray();
		}

		public static void ClearStatuses(object theZombie)
		{
			Zombie z = theZombie as Zombie; Runtime rt;
			if (z == null || !sRuntime.TryGetValue(z, out rt)) return;
			rt.Active.Clear(); rt.SpeedCredit = 0; ResetTint(z, rt);
		}

		private static void ResetTint(Zombie z, Runtime rt)
		{
			if (!rt.TintApplied) return;
			rt.TintApplied = false;
			ApplyColor(z, new SexyColor(255, 255, 255));
		}

		private static void ApplyColor(Zombie z, SexyColor color)
		{
			if (z == null) return;
			// 不再直接写 reanimation.mColorOverride（Zombie.Draw 每帧都会重写该字段）；记录到僵尸实例，由 Draw 每帧与原型着色/原版状态色相乘。
			z.mModHasStatusTint = color.mRed != 255 || color.mGreen != 255 || color.mBlue != 255;
			z.mModStatusTintR = color.mRed;
			z.mModStatusTintG = color.mGreen;
			z.mModStatusTintB = color.mBlue;
		}

		/// <summary>由 Board 僵尸更新循环调用：结算状态 tick/DoT/着色，并返回本帧应执行 Zombie.Update 的次数（0=眩晕，小数减速按累积帧折算，>1=加速）。</summary>
		internal static int BeforeZombieUpdate(Zombie theZombie)
		{
			Runtime rt;
			if (theZombie == null || !sRuntime.TryGetValue(theZombie, out rt) || rt.Active.Count == 0) return 1;
			float speed = 1f;
			SexyColor? tint = null;
			for (int i = rt.Active.Count - 1; i >= 0; i--)
			{
				ModStatusInstance inst = rt.Active[i];
				ModStatusDefinition def = inst.Definition;
				if (def == null || !def.IsActive) { rt.Active.RemoveAt(i); continue; }
				inst.RemainingTicks--;
				if (def.DamagePerTick > 0 && inst.Stacks > 0)
				{
					inst.NextTickIn--;
					if (inst.NextTickIn <= 0)
					{
						inst.NextTickIn = Math.Max(1, def.TickIntervalTicks);
						ModZombieDamageApi.Damage(theZombie, def.DamagePerTick * inst.Stacks, ModZombieDamageKind.StatusEffect, def.Id, 0U);
						if (theZombie.mDead || theZombie.IsDeadOrDying()) break;
					}
				}
				if (inst.RemainingTicks <= 0) { rt.Active.RemoveAt(i); continue; }
				if (def.ApplyChill) theZombie.mChilledCounter = Math.Max(theZombie.mChilledCounter, 2);
				speed *= Math.Max(0f, def.SpeedMultiplier);
				if (def.HasTint && tint == null) tint = new SexyColor(def.TintR, def.TintG, def.TintB);
			}
			if (tint.HasValue)
			{
				ApplyColor(theZombie, tint.Value); rt.TintApplied = true;
			}
			else if (rt.TintApplied) ResetTint(theZombie, rt);
			if (rt.Active.Count == 0) { rt.SpeedCredit = 0; return 1; }
			if (speed <= 0f) return 0;
			rt.SpeedCredit += speed;
			int updates = (int)Math.Floor(rt.SpeedCredit);
			rt.SpeedCredit -= updates;
			return Math.Max(0, Math.Min(4, updates));
		}
	}
}
