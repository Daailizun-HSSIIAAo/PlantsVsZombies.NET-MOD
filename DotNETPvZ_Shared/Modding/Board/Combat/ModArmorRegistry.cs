using System;
using System.Collections.Generic;

namespace Lawn.Modding
{
	/// <summary>防具槽位：Head=一类（头饰，helm 语义），Hand=二类（手持，shield 语义）。</summary>
	public enum ModArmorSlot
	{
		Head = 0,
		Hand = 1
	}

	/// <summary>防具移除结局。</summary>
	public enum ModArmorRemoveReason
	{
		Depleted = 0,
		Stolen = 1,
		Replaced = 2,
		Scripted = 3,
		Killed = 4
	}

	/// <summary>状态档：HP 分数低于 ThresholdFraction×Max 时生效；States[0]=满血档（阈值约定 1）。</summary>
	public sealed class ModArmorState
	{
		public float ThresholdFraction = 1f;
		/// <summary>原版图集图像字符串 Id 或 MOD 美术 Id；空=该档不换图。</summary>
		public string ImageId = string.Empty;
	}

	/// <summary>常用状态阈值曲线。</summary>
	public static class ModArmorStateDefaults
	{
		/// <summary>原版三档曲线助手：[满血, &lt;2/3, &lt;1/3]。</summary>
		public static List<ModArmorState> VanillaThreeForm(string image0, string image1, string image2)
		{
			return new List<ModArmorState>
			{
				new ModArmorState { ThresholdFraction = 1f, ImageId = image0 ?? string.Empty },
				new ModArmorState { ThresholdFraction = 2f / 3f, ImageId = image1 ?? string.Empty },
				new ModArmorState { ThresholdFraction = 1f / 3f, ImageId = image2 ?? string.Empty }
			};
		}
	}

	/// <summary>视觉：僵尸本体（或挂接）重动画上的命名轨道、渲染组与底层轨。</summary>
	public sealed class ModArmorVisual
	{
		public string TrackName;
		public string TrackPrefix;
		public int? RenderGroup;
		public bool HideUnderlyingOnEquip;
		public string UnderlyingTrackName;
	}

	/// <summary>传给防具行为回调的上下文快照。</summary>
	public sealed class ModArmorContext
	{
		public object Zombie;
		public string ArmorId;
		public ModArmorSlot Slot;
		public int Health;
		public int MaxHealth;
		public int StateIndex;
	}

	/// <summary>防具可选行为基类；所有方法有空的默认实现。</summary>
	public abstract class ModArmorBehaviour
	{
		public virtual void OnEquip(ModArmorContext theCtx) { }
		public virtual void OnStateChange(ModArmorContext theCtx, int theOldState, int theNewState) { }
		/// <summary>统一移除回调；被偷时先 OnSteal 再 OnBreak(Stolen)。</summary>
		public virtual void OnBreak(ModArmorContext theCtx, ModArmorRemoveReason theReason) { }
		public virtual void OnSteal(ModArmorContext theCtx) { }
	}

	/// <summary>防具定义（注册期数据，owner 隔离）。</summary>
	public sealed class ModArmorDefinition
	{
		public string OwnerId = string.Empty;
		public bool IsActive { get; internal set; }
		public string Id = string.Empty;
		public string NamespacedId = string.Empty;
		public string Name = string.Empty;
		public string Description = string.Empty;
		public ModArmorSlot Slot;
		public int Health = 100;
		public List<ModArmorState> States;
		public ModArmorVisual Visual;
		public bool Stealable;
		public string BreakParticleId;
		public string BreakSoundId;
		public ModArmorBehaviour Behaviour;
	}

	/// <summary>防具定义注册表。注销定义不会撤销场上实例，见 ModArmorApi 的孤儿语义。</summary>
	public static class ModArmorRegistry
	{
		private static readonly object sLock = new object();
		private static readonly Dictionary<string, ModArmorDefinition> sEntries = new Dictionary<string, ModArmorDefinition>(StringComparer.OrdinalIgnoreCase);

		private static string Owner
		{
			get { string o = ModContext.CurrentOwnerId; return string.IsNullOrEmpty(o) ? "unknown" : o; }
		}

		private static void Log(string theMessage)
		{
			ModDiagnostics.Log("Armor", theMessage);
		}

		private static bool TryNormalizeId(string theId, out string theOwner, out string theLocal, out string theNamespaced)
		{
			theOwner = null; theLocal = null; theNamespaced = null;
			string raw = (theId ?? string.Empty).Trim();
			if (raw.Length == 0) return false;
			int colon = raw.IndexOf(':');
			if (colon < 0)
			{
				if (raw.Trim().Length == 0) return false;
				theOwner = Owner;
				theLocal = raw;
			}
			else
			{
				if (colon == 0 || colon == raw.Length - 1) return false;
				theOwner = raw.Substring(0, colon).Trim();
				theLocal = raw.Substring(colon + 1).Trim();
				if (theOwner.Length == 0 || theLocal.Length == 0 || theLocal.IndexOf(':') >= 0) return false;
			}
			theNamespaced = theOwner + ":" + theLocal;
			return true;
		}

		private static string Key(string theId)
		{
			string owner, local, key;
			return TryNormalizeId(theId, out owner, out local, out key) ? key : string.Empty;
		}

		/// <summary>注册或覆盖防具定义；无效定义抛 ArgumentException。同 Id 重注册替换定义并重新绑定场上实例。</summary>
		public static ModArmorDefinition RegisterArmor(ModArmorDefinition theDef)
		{
			if (theDef == null) throw new ArgumentNullException("theDef");
			string owner, local, namespaced;
			if (!TryNormalizeId(theDef.Id, out owner, out local, out namespaced))
				throw new ArgumentException("Armor Id is required and must be local or owner:local", "theDef");
			if (theDef.Slot != ModArmorSlot.Head && theDef.Slot != ModArmorSlot.Hand)
				throw new ArgumentException("Armor Slot must be Head or Hand", "theDef");
			if (theDef.Health <= 0)
				throw new ArgumentException("Armor Health must be greater than zero", "theDef");
			if (theDef.States != null && theDef.States.Count > 0)
			{
				double previous = double.PositiveInfinity;
				for (int i = 0; i < theDef.States.Count; i++)
				{
					ModArmorState state = theDef.States[i];
					if (state == null) throw new ArgumentException("Armor States cannot contain null entries", "theDef");
					double threshold = state.ThresholdFraction;
					if (double.IsNaN(threshold) || double.IsInfinity(threshold) || threshold <= 0d || threshold > 1d)
						throw new ArgumentException("Armor State ThresholdFraction must be in (0,1]", "theDef");
					if (i == 0 && threshold != 1d)
						throw new ArgumentException("Armor States[0] must be the full-health state with ThresholdFraction = 1", "theDef");
					if (threshold >= previous)
						throw new ArgumentException("Armor States thresholds must be strictly descending", "theDef");
					previous = threshold;
				}
			}
			if (theDef.Visual != null)
			{
				bool hasName = !string.IsNullOrWhiteSpace(theDef.Visual.TrackName);
				bool hasPrefix = !string.IsNullOrWhiteSpace(theDef.Visual.TrackPrefix);
				if (!hasName && !hasPrefix)
					throw new ArgumentException("Armor Visual requires TrackName or TrackPrefix", "theDef");
			}

			theDef.OwnerId = owner;
			theDef.Id = local;
			theDef.NamespacedId = namespaced;
			theDef.IsActive = true;
			ModArmorDefinition registered;
			lock (sLock)
			{
				ModArmorDefinition existing;
				// Replace the registered object instead of retaining retired definitions here.
				// Live instances are rebound by RehydrateForDefinition below; keeping old
				// definitions (and their mod-owned Behaviour objects) statically would keep a
				// collectible mod AssemblyLoadContext alive after a hot reload.
				if (sEntries.TryGetValue(namespaced, out existing) && existing != null && !ReferenceEquals(existing, theDef))
					existing.IsActive = false;
				sEntries[namespaced] = theDef;
				registered = theDef;
			}
			// Rebind instances loaded or kept in memory while the definition was unavailable.
			ModArmorApi.RehydrateForDefinition(registered);
			return registered;
		}

		public static bool UnregisterArmor(string armorId)
		{
			string key = Key(armorId);
			if (key.Length == 0) return false;
			lock (sLock)
			{
				ModArmorDefinition old;
			if (!sEntries.TryGetValue(key, out old)) return false;
			sEntries.Remove(key);
			if (old != null) old.IsActive = false;
			return true;
			}
		}

		public static ModArmorDefinition GetArmorById(string armorId)
		{
			ModArmorDefinition def;
			return TryGetArmorById(armorId, out def) ? def : null;
		}

		public static bool TryGetArmorById(string armorId, out ModArmorDefinition def)
		{
			def = null;
			string key = Key(armorId);
			if (key.Length == 0) return false;
			lock (sLock)
			{
				ModArmorDefinition found;
				if (!sEntries.TryGetValue(key, out found) || found == null) return false;
				def = found;
				return true;
			}
		}

		public static void RemoveArmorsByOwner(string ownerId)
		{
			if (string.IsNullOrEmpty(ownerId)) return;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, ModArmorDefinition> kv in sEntries)
					if (string.Equals(kv.Value.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++)
				{
					ModArmorDefinition old;
					if (sEntries.TryGetValue(keys[i], out old) && old != null)
					{
						old.IsActive = false;
					}
					sEntries.Remove(keys[i]);
				}
			}
		}

		internal static ModArmorDefinition FindActive(string theNamespacedId)
		{
			if (string.IsNullOrEmpty(theNamespacedId)) return null;
			lock (sLock)
			{
				ModArmorDefinition def;
				return sEntries.TryGetValue(theNamespacedId, out def) && def != null && def.IsActive ? def : null;
			}
		}

		internal static ModArmorDefinition FindAny(string theNamespacedId)
		{
			if (string.IsNullOrEmpty(theNamespacedId)) return null;
			lock (sLock)
			{
				ModArmorDefinition def;
				return sEntries.TryGetValue(theNamespacedId, out def) ? def : null;
			}
		}

		internal static void LogMissing(string theOperation, string theArmorId, Zombie theZombie, ModArmorSlot theSlot, string theReason)
		{
			Log(theOperation + " armor='" + (theArmorId ?? string.Empty) + "' zombie=" + (theZombie == null ? "null" : theZombie.GetType().Name) + " slot=" + theSlot + " reason=" + theReason);
		}
	}
}
