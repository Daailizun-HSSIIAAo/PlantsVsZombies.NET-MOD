// ============================================================================
// 关卡获胜奖励界面 API：
//   ModAwardCategory —— 奖励分类（首页顺序：特殊物品 > 新植物 > 植物新形态 > 其他）
//   ModAwardSpec / ModAwardPage —— 交由注册 MOD 提供绘制与文本描述的奖励页
//   ModAwardRegistry —— 常驻注册 / 一次性提交 / 收集并排序奖励页
//   ModAwardUnlockApi —— 新植物与植物新形态的解锁机制：
//                        完全自定义条件，或默认便捷方法「通过某关获得」
//
// AwardScreen 只负责底板、箭头翻页、页码与布局；具体怎么画、画什么文字都由注册者决定。
// 一次性提交（Submit）用于 ModLevelEventApi.LevelWon 回调里上报「本关新获得」的奖励；
// 常驻注册（Register）配合 IsAvailable 用于每次结算动态判定。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Reflection;
using Sexy;

namespace Lawn.Modding
{
	/// <summary>奖励类别：决定首页优先级。特殊物品 &gt; 新植物 &gt; 植物新形态，其余按 Priority 排序。</summary>
	public enum ModAwardCategory
	{
		SpecialItem = 0,
		NewPlant = 1,
		NewPlantForm = 2,
		Other = 3
	}

	/// <summary>注册给奖励界面的一条奖励。绘制与文本描述都交给注册者。</summary>
	public sealed class ModAwardSpec
	{
		public string Id = string.Empty;
		/// <summary>标题（可写 [LOCALIZATION_KEY] 或普通文字），交由注册者提供。</summary>
		public string Title = string.Empty;
		/// <summary>文本描述，交由注册者提供。</summary>
		public string Description = string.Empty;
		public ModAwardCategory Category = ModAwardCategory.Other;
		/// <summary>同类别内优先级，数值越大越靠前。</summary>
		public int Priority = 0;
		/// <summary>图标/内容绘制回调，坐标是 800x480 逻辑虚拟屏的奖励展示区；可空（只显示文本）。</summary>
		public Action<ModDrawContext, ModUIRect> Draw;
		/// <summary>可选：本页是否展示；null 视为始终展示。</summary>
		public Func<bool> IsAvailable;
		/// <summary>历史语义：true 表示一次性提交，false 表示常驻注册。当前实现中 Register/Submit 由调用入口决定归属，CollectPages 不读取此字段；一次性清理由 Submit 进入待处理队列以及 AwardScreen 调用 ClearPending 完成。</summary>
		public bool OneShot = false;
		/// <summary>引擎填充：命名空间 Id（owner:local）。</summary>
		public string NamespacedId = string.Empty;
		/// <summary>引擎填充：注册者 Owner Id。</summary>
		public string OwnerId = string.Empty;
	}

	/// <summary>结算时构造出的只读奖励页。</summary>
	public sealed class ModAwardPage
	{
		public string Id = string.Empty;
		public string OwnerId = string.Empty;
		public string Title = string.Empty;
		public string Description = string.Empty;
		public ModAwardCategory Category = ModAwardCategory.Other;
		public int Priority = 0;
		public int Order = 0;
		public Action<ModDrawContext, ModUIRect> Draw;
		/// <summary>可选：整屏绘制（如纸质便笺等原版特殊页），参数是 Sexy.Graphics；存在时跳过标准底板与图标区。ModAwardRegistry.CollectPages 构造的页面不会设置此回调，目前只有 AwardScreen 内置的便笺页直接使用它。</summary>
		public Action<object> FullScreenDraw;
	}

	/// <summary>奖励页注册与提交入口。</summary>
	public static class ModAwardRegistry
	{
		private static readonly object sLock = new object();
		private static readonly List<ModAwardSpec> sRegistered = new List<ModAwardSpec>();
		private static readonly List<ModAwardSpec> sPending = new List<ModAwardSpec>();
		private static int sOrder = 0;

		private static string ResolveOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			return owner != null ? owner.Id : ModContext.CurrentOwnerId;
		}

		private static string NormalizeId(string theInput, string theOwner)
		{
			if (string.IsNullOrWhiteSpace(theInput)) return string.Empty;
			string s = theInput.Trim();
			if (s.IndexOf(':') >= 0) return s;
			return string.IsNullOrEmpty(theOwner) ? s : theOwner + ":" + s;
		}

		private static void Validate(ModAwardSpec theSpec)
		{
			if (theSpec == null) throw new ArgumentNullException("theSpec");
			if (string.IsNullOrWhiteSpace(theSpec.Id)) throw new ArgumentException("Award Id is required.", "theSpec");
			if (theSpec.Draw == null && string.IsNullOrWhiteSpace(theSpec.Description) && string.IsNullOrWhiteSpace(theSpec.Title))
				throw new ArgumentException("Award must provide Draw or Title/Description.", "theSpec");
		}

		/// <summary>常驻注册一条奖励页（同 Id 覆盖）。返回命名空间 Id。</summary>
		public static string Register(ModAwardSpec theSpec)
		{
			Validate(theSpec);
			string owner = ResolveOwner(Assembly.GetCallingAssembly());
			string ns = NormalizeId(theSpec.Id, owner);
			lock (sLock)
			{
				ModAwardSpec copy = CopySpec(theSpec, ns, owner);
				for (int i = 0; i < sRegistered.Count; i++)
				{
					if (string.Equals(sRegistered[i].NamespacedId, ns, StringComparison.OrdinalIgnoreCase))
					{
						sRegistered[i] = copy;
						return ns;
					}
				}
				sRegistered.Add(copy);
				return ns;
			}
		}

		/// <summary>一次性提交一条奖励页，在本次关卡结算的奖励界面里显示，展示后自动消费。</summary>
		public static string Submit(ModAwardSpec theSpec)
		{
			Validate(theSpec);
			string owner = ResolveOwner(Assembly.GetCallingAssembly());
			string ns = NormalizeId(theSpec.Id, owner);
			lock (sLock)
			{
				ModAwardSpec copy = CopySpec(theSpec, ns, owner);
				// 同一 Id 的一次性提交去重（覆盖旧内容），避免重复结算/重复回调时重复展示同一页。
				for (int i = 0; i < sPending.Count; i++)
				{
					if (string.Equals(sPending[i].NamespacedId, ns, StringComparison.OrdinalIgnoreCase)) { sPending[i] = copy; return ns; }
				}
				sPending.Add(copy);
				return ns;
			}
		}

		private static ModAwardSpec CopySpec(ModAwardSpec theSpec, string theNamespacedId, string theOwner)
		{
			return new ModAwardSpec
			{
				Id = theNamespacedId,
				NamespacedId = theNamespacedId,
				OwnerId = theOwner,
				Title = theSpec.Title ?? string.Empty,
				Description = theSpec.Description ?? string.Empty,
				Category = theSpec.Category,
				Priority = theSpec.Priority,
				Draw = theSpec.Draw,
				IsAvailable = theSpec.IsAvailable,
				OneShot = theSpec.OneShot
			};
		}

		public static bool Unregister(string theId)
		{
			string ns = NormalizeId(theId, ResolveOwner(Assembly.GetCallingAssembly()));
			if (ns.Length == 0) return false;
			lock (sLock)
			{
				bool removed = false;
				for (int i = sRegistered.Count - 1; i >= 0; i--)
				{
					if (string.Equals(sRegistered[i].NamespacedId, ns, StringComparison.OrdinalIgnoreCase)) { sRegistered.RemoveAt(i); removed = true; }
				}
				for (int i = sPending.Count - 1; i >= 0; i--)
				{
					if (string.Equals(sPending[i].NamespacedId, ns, StringComparison.OrdinalIgnoreCase)) { sPending.RemoveAt(i); removed = true; }
				}
				return removed;
			}
		}

		public static int ClearByOwner(string theOwnerId)
		{
			if (string.IsNullOrWhiteSpace(theOwnerId)) return 0;
			lock (sLock)
			{
				int n = 0;
				for (int i = sRegistered.Count - 1; i >= 0; i--)
				{
					if (string.Equals(sRegistered[i].OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) { sRegistered.RemoveAt(i); n++; }
				}
				for (int i = sPending.Count - 1; i >= 0; i--)
				{
					if (string.Equals(sPending[i].OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) { sPending.RemoveAt(i); n++; }
				}
				return n;
			}
		}

		/// <summary>清空尚未消费的一次性奖励（切换界面/放弃结算时调用）。</summary>
		public static int ClearPending()
		{
			lock (sLock)
			{
				int n = sPending.Count;
				sPending.Clear();
				return n;
			}
		}

		public static int PendingCount { get { lock (sLock) { return sPending.Count; } } }

		public static string[] GetRegisteredIds()
		{
			lock (sLock)
			{
				List<string> ids = new List<string>();
				for (int i = 0; i < sRegistered.Count; i++) ids.Add(sRegistered[i].NamespacedId);
				return ids.ToArray();
			}
		}

		/// <summary>收集所有可用奖励页并按首页优先级排序：类别升序（特殊物品 &gt; 新植物 &gt; 植物新形态 &gt; 其他），同类按 Priority 降序。</summary>
		public static ModAwardPage[] CollectPages()
		{
			List<ModAwardSpec> sources = new List<ModAwardSpec>();
			lock (sLock)
			{
				sources.AddRange(sRegistered);
				sources.AddRange(sPending);
			}
			List<ModAwardPage> pages = new List<ModAwardPage>();
			for (int i = 0; i < sources.Count; i++)
			{
				ModAwardSpec s = sources[i];
				try { if (s.IsAvailable != null && !s.IsAvailable()) continue; } catch { continue; }
				pages.Add(new ModAwardPage
				{
					Id = s.NamespacedId, OwnerId = s.OwnerId, Title = s.Title, Description = s.Description,
					Category = s.Category, Priority = s.Priority, Order = sOrder++, Draw = s.Draw
				});
			}
			pages.Sort(delegate(ModAwardPage a, ModAwardPage b)
			{
				int c = ((int)a.Category).CompareTo((int)b.Category);
				if (c != 0) return c;
				c = b.Priority.CompareTo(a.Priority);
				return c != 0 ? c : a.Order.CompareTo(b.Order);
			});
			return pages.ToArray();
		}

		internal static void SortPages(List<ModAwardPage> thePages)
		{
			thePages.Sort(delegate(ModAwardPage a, ModAwardPage b)
			{
				int c = ((int)a.Category).CompareTo((int)b.Category);
				if (c != 0) return c;
				c = b.Priority.CompareTo(a.Priority);
				return c != 0 ? c : a.Order.CompareTo(b.Order);
			});
		}
	}

	/// <summary>新植物 / 植物新形态 / 特殊物品的解锁声明。</summary>
	public sealed class ModAwardUnlockSpec
	{
		public string Id = string.Empty;
		public ModAwardCategory Category = ModAwardCategory.NewPlantForm;
		public string Title = string.Empty;
		public string Description = string.Empty;
		public int Priority = 0;
		public Action<ModDrawContext, ModUIRect> Draw;
		/// <summary>完全自定义解锁判定，参数是 LawnApp；非 null 时优先于此项的默认按关判定。</summary>
		public Func<object, bool> IsUnlocked;
		/// <summary>解锁回调（注册者自行处理存档/状态变更），参数是 LawnApp。</summary>
		public Action<object> OnUnlocked;
		/// <summary>默认便捷方法：通过第几关后解锁（用原版冒险进度判定，天然持久化）。-1 表示不启用。</summary>
		public int UnlockAfterLevel = -1;
		/// <summary>可选：仅在该 GameMode 下按关解锁。</summary>
		public GameMode? UnlockAfterMode;
		/// <summary>可选：绑定的自定义植物 Id（如 "my_plant"，自动按注册者 owner 补前缀）。绑定后该植物受此规则可用性控制。</summary>
		public string PlantId = string.Empty;
		/// <summary>可选：绑定的植物形态 Id（如 "my_form"，自动按注册者 owner 补前缀）。绑定后该形态在可用前不可选/不可切换。</summary>
		public string FormId = string.Empty;
		public string NamespacedId = string.Empty;
		public string OwnerId = string.Empty;
	}

	/// <summary>
	/// 植物新形态 / 新植物的解锁 API。
	/// 注册者可以给出完全自定义的 IsUnlocked / OnUnlocked，也可以直接用 UnlockByLevel 便捷方法
	/// 声明「通过某关获得」，在对应关的奖励界面上会自动作为首页奖励展示。
	/// </summary>
	public static class ModAwardUnlockApi
	{
		private static readonly object sLock = new object();
		private static readonly List<ModAwardUnlockSpec> sSpecs = new List<ModAwardUnlockSpec>();
		// 已展示过的解锁项（按 Owner 分组），保证同一解锁条件只展示/触发一次 OnUnlocked。
		private static readonly Dictionary<string, HashSet<string>> sShownByOwner = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

		private static string ResolveOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			return owner != null ? owner.Id : ModContext.CurrentOwnerId;
		}

		private static string NormalizeId(string theInput, string theOwner)
		{
			if (string.IsNullOrWhiteSpace(theInput)) return string.Empty;
			string s = theInput.Trim();
			if (s.IndexOf(':') >= 0) return s;
			return string.IsNullOrEmpty(theOwner) ? s : theOwner + ":" + s;
		}

		private static bool IsShown(ModAwardUnlockSpec theSpec)
		{
			if (theSpec == null || string.IsNullOrEmpty(theSpec.OwnerId)) return false;
			lock (sLock)
			{
				HashSet<string> set;
				return sShownByOwner.TryGetValue(theSpec.OwnerId, out set) && set != null && set.Contains(theSpec.NamespacedId);
			}
		}

		internal static void MarkShown(ModAwardUnlockSpec theSpec)
		{
			if (theSpec == null || string.IsNullOrEmpty(theSpec.OwnerId) || string.IsNullOrEmpty(theSpec.NamespacedId)) return;
			lock (sLock)
			{
				HashSet<string> set;
				if (!sShownByOwner.TryGetValue(theSpec.OwnerId, out set) || set == null) { set = new HashSet<string>(StringComparer.OrdinalIgnoreCase); sShownByOwner[theSpec.OwnerId] = set; }
				set.Add(theSpec.NamespacedId);
			}
		}

		private static void RemoveShown(string theNamespacedId)
		{
			if (string.IsNullOrEmpty(theNamespacedId)) return;
			foreach (HashSet<string> set in sShownByOwner.Values) if (set != null) set.Remove(theNamespacedId);
		}

		/// <summary>注册一条完全自定义的解锁规则。</summary>
		public static string Register(ModAwardUnlockSpec theSpec)
		{
			if (theSpec == null) throw new ArgumentNullException("theSpec");
			if (string.IsNullOrWhiteSpace(theSpec.Id)) throw new ArgumentException("Unlock Id is required.", "theSpec");
			if (theSpec.IsUnlocked == null && theSpec.UnlockAfterLevel < 0)
				throw new ArgumentException("Unlock rule needs IsUnlocked or UnlockAfterLevel.", "theSpec");
			string owner = ResolveOwner(Assembly.GetCallingAssembly());
			string ns = NormalizeId(theSpec.Id, owner);
			lock (sLock)
			{
				ModAwardUnlockSpec copy = new ModAwardUnlockSpec
				{
					Id = ns, NamespacedId = ns, OwnerId = owner, Category = theSpec.Category,
					Title = theSpec.Title ?? string.Empty,
					Description = theSpec.Description ?? string.Empty, Priority = theSpec.Priority, Draw = theSpec.Draw,
					IsUnlocked = theSpec.IsUnlocked, OnUnlocked = theSpec.OnUnlocked,
					UnlockAfterLevel = theSpec.UnlockAfterLevel, UnlockAfterMode = theSpec.UnlockAfterMode,
					PlantId = (theSpec.PlantId ?? string.Empty).Trim(), FormId = (theSpec.FormId ?? string.Empty).Trim()
				};
				RemoveShown(ns);
				for (int i = 0; i < sSpecs.Count; i++)
				{
					if (string.Equals(sSpecs[i].NamespacedId, ns, StringComparison.OrdinalIgnoreCase)) { sSpecs[i] = copy; return ns; }
				}
				sSpecs.Add(copy);
				return ns;
			}
		}

		/// <summary>默认便捷方法：通过冒险第 theLevel 关后解锁，标题/描述/绘制都由注册者提供。</summary>
		public static string UnlockByLevel(string theId, int theLevel, string theTitle, string theDescription,
			Action<ModDrawContext, ModUIRect> theDraw = null, ModAwardCategory theCategory = ModAwardCategory.NewPlantForm, int thePriority = 0)
		{
			return Register(new ModAwardUnlockSpec
			{
				Id = theId, Category = theCategory, Title = theTitle, Description = theDescription,
				Draw = theDraw, Priority = thePriority, UnlockAfterLevel = theLevel
			});
		}

		/// <summary>默认便捷方法：在指定模式通过第 theLevel 关后解锁。</summary>
		public static string UnlockByLevel(string theId, GameMode theMode, int theLevel, string theTitle, string theDescription,
			Action<ModDrawContext, ModUIRect> theDraw = null, ModAwardCategory theCategory = ModAwardCategory.NewPlantForm, int thePriority = 0)
		{
			return Register(new ModAwardUnlockSpec
			{
				Id = theId, Category = theCategory, Title = theTitle, Description = theDescription,
				Draw = theDraw, Priority = thePriority, UnlockAfterLevel = theLevel, UnlockAfterMode = theMode
			});
		}

		/// <summary>默认便捷方法：绑定自定义植物并通过冒险第 theLevel 关后解锁。</summary>
		public static string UnlockPlantByLevel(string theId, string thePlantId, int theLevel, string theTitle, string theDescription,
			Action<ModDrawContext, ModUIRect> theDraw = null, ModAwardCategory theCategory = ModAwardCategory.NewPlant, int thePriority = 0)
		{
			return Register(new ModAwardUnlockSpec
			{
				Id = theId, Category = theCategory, Title = theTitle, Description = theDescription,
				Draw = theDraw, Priority = thePriority, UnlockAfterLevel = theLevel, PlantId = thePlantId
			});
		}

		/// <summary>默认便捷方法：绑定自定义植物并在指定模式通过第 theLevel 关后解锁。</summary>
		public static string UnlockPlantByLevel(string theId, string thePlantId, GameMode theMode, int theLevel, string theTitle, string theDescription,
			Action<ModDrawContext, ModUIRect> theDraw = null, ModAwardCategory theCategory = ModAwardCategory.NewPlant, int thePriority = 0)
		{
			return Register(new ModAwardUnlockSpec
			{
				Id = theId, Category = theCategory, Title = theTitle, Description = theDescription,
				Draw = theDraw, Priority = thePriority, UnlockAfterLevel = theLevel, UnlockAfterMode = theMode, PlantId = thePlantId
			});
		}

		/// <summary>默认便捷方法：绑定植物形态并通过冒险第 theLevel 关后解锁。</summary>
		public static string UnlockPlantFormByLevel(string theId, string theFormId, int theLevel, string theTitle, string theDescription,
			Action<ModDrawContext, ModUIRect> theDraw = null, ModAwardCategory theCategory = ModAwardCategory.NewPlantForm, int thePriority = 0)
		{
			return Register(new ModAwardUnlockSpec
			{
				Id = theId, Category = theCategory, Title = theTitle, Description = theDescription,
				Draw = theDraw, Priority = thePriority, UnlockAfterLevel = theLevel, FormId = theFormId
			});
		}

		/// <summary>默认便捷方法：绑定植物形态并在指定模式通过第 theLevel 关后解锁。</summary>
		public static string UnlockPlantFormByLevel(string theId, string theFormId, GameMode theMode, int theLevel, string theTitle, string theDescription,
			Action<ModDrawContext, ModUIRect> theDraw = null, ModAwardCategory theCategory = ModAwardCategory.NewPlantForm, int thePriority = 0)
		{
			return Register(new ModAwardUnlockSpec
			{
				Id = theId, Category = theCategory, Title = theTitle, Description = theDescription,
				Draw = theDraw, Priority = thePriority, UnlockAfterLevel = theLevel, UnlockAfterMode = theMode, FormId = theFormId
			});
		}

		public static bool Unregister(string theId)
		{
			string ns = NormalizeId(theId, ResolveOwner(Assembly.GetCallingAssembly()));
			if (ns.Length == 0) return false;
			lock (sLock)
			{
				for (int i = sSpecs.Count - 1; i >= 0; i--)
				{
					if (string.Equals(sSpecs[i].NamespacedId, ns, StringComparison.OrdinalIgnoreCase)) { sSpecs.RemoveAt(i); RemoveShown(ns); return true; }
				}
				return false;
			}
		}

		public static int ClearByOwner(string theOwnerId)
		{
			if (string.IsNullOrWhiteSpace(theOwnerId)) return 0;
			lock (sLock)
			{
				int n = 0;
				for (int i = sSpecs.Count - 1; i >= 0; i--)
				{
					if (string.Equals(sSpecs[i].OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) { sSpecs.RemoveAt(i); n++; }
				}
				sShownByOwner.Remove(theOwnerId);
				return n;
			}
		}

		public static ModAwardUnlockSpec[] GetRegistered()
		{
			lock (sLock) { return sSpecs.ToArray(); }
		}

		internal static bool Evaluate(ModAwardUnlockSpec theSpec, LawnApp theApp)
		{
			if (theSpec == null || theApp == null) return false;
			if (theSpec.IsUnlocked != null)
			{
				try { return theSpec.IsUnlocked(theApp); } catch { return false; }
			}
			if (theSpec.UnlockAfterLevel < 0 || theApp.mPlayerInfo == null) return false;
			if (theSpec.UnlockAfterMode.HasValue && theApp.mGameMode != theSpec.UnlockAfterMode.Value) return false;
			// mPlayerInfo.GetLevel() 是下一关关号，> theLevel 即已经通过第 theLevel 关。
			return theApp.mPlayerInfo.GetLevel() > theSpec.UnlockAfterLevel;
		}

		public static bool IsUnlocked(string theId, object theApp)
		{
			LawnApp app = theApp as LawnApp;
			if (app == null) return false;
			string ns = NormalizeId(theId, ResolveOwner(Assembly.GetCallingAssembly()));
			ModAwardUnlockSpec[] all = GetRegistered();
			for (int i = 0; i < all.Length; i++)
				if (string.Equals(all[i].NamespacedId, ns, StringComparison.OrdinalIgnoreCase)) return Evaluate(all[i], app);
			return false;
		}

		/// <summary>检查植物是否被绑定的解锁规则放行：仅当存在绑定该植物且当前已解锁的规则时返回 true；无绑定规则或规则未解锁时均返回 false。调用方 LawnApp 会在调用本方法前单独放行标记了 AlwaysAvailable 的植物，本方法本身不读取该字段。</summary>
		internal static bool IsPlantUnlocked(int theSeedType, LawnApp theApp)
		{
			ModPlantDefinition def = ModContentRegistry.GetPlantDefinition(theSeedType);
			if (def == null) return false;
			string plantNs = string.IsNullOrEmpty(def.NamespacedId) ? NormalizeId(def.Id, def.OwnerId) : def.NamespacedId;
			if (string.IsNullOrEmpty(plantNs)) return false;
			ModAwardUnlockSpec[] all = GetRegistered();
			for (int i = 0; i < all.Length; i++)
			{
				ModAwardUnlockSpec s = all[i];
				if (string.IsNullOrWhiteSpace(s.PlantId)) continue;
				if (!string.Equals(NormalizeId(s.PlantId, s.OwnerId), plantNs, StringComparison.OrdinalIgnoreCase)) continue;
				if (Evaluate(s, theApp)) return true;
			}
			return false;
		}

		public static bool IsPlantUnlocked(int theSeedType, object theApp)
		{
			return IsPlantUnlocked(theSeedType, theApp as LawnApp);
		}

		/// <summary>形态是否可用：未绑定任何解锁规则的形态默认可用；有绑定规则时任一规则解锁即放行。</summary>
		internal static bool IsPlantFormUnlocked(int theSeedType, int theFormIndex, LawnApp theApp)
		{
			string formNs = ModContentRegistry.GetPlantFormId(theSeedType, theFormIndex);
			if (string.IsNullOrEmpty(formNs)) return true;
			ModAwardUnlockSpec[] all = GetRegistered();
			bool bound = false;
			for (int i = 0; i < all.Length; i++)
			{
				ModAwardUnlockSpec s = all[i];
				if (string.IsNullOrWhiteSpace(s.FormId)) continue;
				if (!string.Equals(NormalizeId(s.FormId, s.OwnerId), formNs, StringComparison.OrdinalIgnoreCase)) continue;
				bound = true;
				if (Evaluate(s, theApp)) return true;
			}
			return !bound;
		}

		public static bool IsPlantFormUnlocked(int theSeedType, int theFormIndex, object theApp)
		{
			return IsPlantFormUnlocked(theSeedType, theFormIndex, theApp as LawnApp);
		}

		/// <summary>收集在第 theJustFinishedLevel 关获胜时新解锁、应在奖励界面展示的条目（已展示过的不再重复返回）。</summary>
		internal static ModAwardUnlockSpec[] CollectNewlyUnlocked(LawnApp theApp, int theJustFinishedLevel, bool theIsAdventure)
		{
			ModAwardUnlockSpec[] all = GetRegistered();
			List<ModAwardUnlockSpec> result = new List<ModAwardUnlockSpec>();
			for (int i = 0; i < all.Length; i++)
			{
				ModAwardUnlockSpec s = all[i];
				if (!Evaluate(s, theApp)) continue;
				if (s.IsUnlocked == null)
				{
					// 默认按关解锁：只在刚通过那一关时出现，且仅冒险模式。
					if (!theIsAdventure || s.UnlockAfterLevel != theJustFinishedLevel) continue;
					if (s.UnlockAfterMode.HasValue && theApp.mGameMode != s.UnlockAfterMode.Value) continue;
				}
				if (IsShown(s)) continue;
				result.Add(s);
			}
			return result.ToArray();
		}
	}
}
