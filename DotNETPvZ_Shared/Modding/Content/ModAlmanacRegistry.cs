// ============================================================================
// P2-18 图鉴条目扩展：注册自定义植物/僵尸原型的图鉴标题与描述文本（纯文本，不涉及美术）。
// 植物图鉴自动收录所有活跃自定义植物；僵尸图鉴从活跃自定义僵尸原型中按可见性筛选：
// 默认仅普通新僵尸显示，精英原型需显式 Show；标题/描述可由 ModAlmanacEntry 覆盖。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Linq;

namespace Lawn.Modding
{
	public sealed class ModAlmanacEntry
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>"plant" 或 "zombie"。</summary>
		public string Kind = "plant";
		public string TargetContentId = string.Empty;
		public string Title = string.Empty;
		public string Description = string.Empty;
	}

	public static class ModAlmanacRegistry
	{
		private static readonly object sLock = new object();
		private static readonly Dictionary<string, ModAlmanacEntry> sEntries = new Dictionary<string, ModAlmanacEntry>(StringComparer.OrdinalIgnoreCase);

		/// <summary>参与精英体系的僵尸原型（ElitePoints&gt;0 或声明了 ParentArchetypeId 的子精英）。</summary>
		public static bool IsEliteZombieArchetype(ModZombieArchetypeDefinition theDefinition)
		{
			return theDefinition != null && (theDefinition.ElitePoints > 0 || !string.IsNullOrEmpty(theDefinition.ParentArchetypeId));
		}

		/// <summary>
		/// 是否在僵尸图鉴画廊显示：仅活跃自定义原型；Auto 时精英默认隐藏、普通新僵尸默认显示；
		/// Show/Hide 可显式覆盖。显示后的标题/描述优先使用 Kind 匹配且 TargetContentId 等于该原型命名空间 Id 的 ModAlmanacEntry（条目自身 Id 可不同），字段为空时回退通用自动生成文案。
		/// </summary>
		public static bool IsZombieVisibleInAlmanac(ModZombieArchetypeDefinition theDefinition)
		{
			if (theDefinition == null || !theDefinition.IsActive) return false;
			switch (theDefinition.AlmanacVisibility)
			{
				case ModAlmanacVisibility.Show: return true;
				case ModAlmanacVisibility.Hide: return false;
				default: return !IsEliteZombieArchetype(theDefinition);
			}
		}

		public static bool IsZombieVisibleInAlmanac(int theArchetypeId)
		{
			ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(theArchetypeId);
			return IsZombieVisibleInAlmanac(def);
		}

		/// <summary>
		/// 选卡界面僵尸预览的可见性（与主图鉴独立）：仅活跃原型且 ShowInSeedPreview=true 才可能展示，ShowInSeedPreview=false 明确从预览隐藏。
		/// 普通新僵尸默认展示，即使为避免进入图鉴而设为 AlmanacVisibility.Hide 也仍在预览展示；精英默认不展示，仅当主图鉴可见（AlmanacVisibility.Show）时才出现。
		/// </summary>
		public static bool IsZombieVisibleInSeedPreview(ModZombieArchetypeDefinition theDefinition)
		{
			if (theDefinition == null || !theDefinition.IsActive || !theDefinition.ShowInSeedPreview) return false;
			if (IsEliteZombieArchetype(theDefinition)) return IsZombieVisibleInAlmanac(theDefinition);
			return true;
		}

		public static bool IsZombieVisibleInSeedPreview(int theArchetypeId)
		{
			return IsZombieVisibleInSeedPreview(ModContentRegistry.GetZombieArchetype(theArchetypeId));
		}

		/// <summary>按命名空间 Id（或全局唯一匹配的本地名）设置图鉴可见性并直接修改活动原型定义；Id 为空、原型不存在或未激活时返回 false。</summary>
		public static bool SetZombieVisibility(string theZombieId, ModAlmanacVisibility theVisibility)
		{
			if (string.IsNullOrWhiteSpace(theZombieId)) return false;
			int id;
			if (!ModContentRegistry.TryGetZombieArchetypeId(theZombieId.Trim(), out id)) return false;
			ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(id);
			if (def == null || !def.IsActive) return false;
			def.AlmanacVisibility = theVisibility;
			return true;
		}

		public static ModAlmanacEntry RegisterEntry(ModAlmanacEntry theEntry)
		{
			if (theEntry == null || string.IsNullOrEmpty(theEntry.Id)) throw new ArgumentException("图鉴条目与 Id 不能为空");
			theEntry.Kind = string.Equals(theEntry.Kind, "zombie", StringComparison.OrdinalIgnoreCase) ? "zombie" : "plant";
			if (string.IsNullOrEmpty(theEntry.TargetContentId)) throw new ArgumentException("图鉴条目必须指定 TargetContentId");
			string owner = ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly()).Id;
			lock (sLock)
			{
				ModAlmanacEntry old;
				if (sEntries.TryGetValue(theEntry.Id, out old) && old != null && !string.Equals(old.OwnerId, owner, StringComparison.OrdinalIgnoreCase) && !string.Equals(owner, "unknown", StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("图鉴条目 Id 冲突: " + theEntry.Id);
				theEntry.OwnerId = owner; sEntries[theEntry.Id] = theEntry;
				return theEntry;
			}
		}

		public static ModAlmanacEntry[] GetEntries(string theKind = null)
		{
			lock (sLock) { return sEntries.Values.Where(e => e != null && (string.IsNullOrEmpty(theKind) || string.Equals(e.Kind, theKind, StringComparison.OrdinalIgnoreCase))).OrderBy(e => e.Id).ToArray(); }
		}

		public static ModAlmanacEntry FindPlantEntry(int theSeedType)
		{
			ModPlantDefinition def; if (!TryGetActivePlant(theSeedType, out def)) return null;
			lock (sLock) { return sEntries.Values.FirstOrDefault(e => e != null && e.Kind == "plant" && string.Equals(e.TargetContentId, def.Id, StringComparison.OrdinalIgnoreCase)); }
		}

		public static ModAlmanacEntry FindZombieEntry(int theArchetypeId)
		{
			ModZombieArchetypeDefinition def; if (!TryGetActiveZombie(theArchetypeId, out def)) return null;
			lock (sLock) { return sEntries.Values.FirstOrDefault(e => e != null && e.Kind == "zombie" && string.Equals(e.TargetContentId, def.Id, StringComparison.OrdinalIgnoreCase)); }
		}

		private static bool TryGetActivePlant(int seed, out ModPlantDefinition def)
		{
			def = ModContentRegistry.GetPlantDefinition(seed); return def != null && def.IsActive;
		}
		private static bool TryGetActiveZombie(int id, out ModZombieArchetypeDefinition def)
		{
			def = ModContentRegistry.GetZombieArchetype(id); return def != null && def.IsActive;
		}

		public static string GetPlantTitle(int theSeedType)
		{
			ModAlmanacEntry e = FindPlantEntry(theSeedType);
			if (e != null && !string.IsNullOrEmpty(e.Title)) return e.Title;
			ModPlantDefinition d; return TryGetActivePlant(theSeedType, out d) && !string.IsNullOrEmpty(d.Name) ? d.Name : "MOD 植物";
		}

		public static string GetPlantDescription(int theSeedType)
		{
			ModAlmanacEntry e = FindPlantEntry(theSeedType);
			if (e != null && !string.IsNullOrEmpty(e.Description)) return e.Description;
			ModPlantDefinition d; if (!TryGetActivePlant(theSeedType, out d)) return string.Empty;
			return "{NORMAL}" + (string.IsNullOrEmpty(d.Name) ? d.Id : d.Name) + "\n由 MOD 添加的自定义植物（Id: " + d.Id + "）。";
		}

		public static string GetZombieTitle(int theArchetypeId)
		{
			ModAlmanacEntry e = FindZombieEntry(theArchetypeId);
			if (e != null && !string.IsNullOrEmpty(e.Title)) return e.Title;
			ModZombieArchetypeDefinition d; return TryGetActiveZombie(theArchetypeId, out d) && !string.IsNullOrEmpty(d.Name) ? d.Name : "MOD 僵尸";
		}

		public static string GetZombieDescription(int theArchetypeId)
		{
			ModAlmanacEntry e = FindZombieEntry(theArchetypeId);
			if (e != null && !string.IsNullOrEmpty(e.Description)) return "{NORMAL}" + e.Description;
			ModZombieArchetypeDefinition d; if (!TryGetActiveZombie(theArchetypeId, out d)) return string.Empty;
			string desc = string.IsNullOrEmpty(d.Description) ? "由 MOD 添加的自定义僵尸原型。" : d.Description;
			return "{NORMAL}" + (string.IsNullOrEmpty(d.Name) ? d.Id : d.Name) + "\n" + desc + "\n精英点数: " + d.ElitePoints + " 基础原型: " + d.BaseZombieType;
		}

		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			lock (sLock)
			{
				List<string> ids = sEntries.Where(kv => kv.Value != null && string.Equals(kv.Value.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList();
				foreach (string id in ids) sEntries.Remove(id);
				return ids.Count;
			}
		}
	}
}
