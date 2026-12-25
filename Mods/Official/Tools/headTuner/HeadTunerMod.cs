using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Lawn;
using Lawn.Modding;
using System.Text;

namespace HeadTuner
{
	/// <summary>官方可视化头部/附件调节器：独立空白草坪沙盒 + 僵尸原型列表 + 可调附件部位列表 + 黑色3秒高亮 + 可调精度 + 可移动面板。</summary>
	public static class HeadTunerMod
	{
		public const string ModId = "head_tuner";
		public const string SandboxLevelId = "head_tuner.lab";
		public const string FreezeStatusId = "head_tuner.preview_freeze";
		private const int PanelW = 480, PanelH = 430;
		private const int HighlightTicks = 180;

		private sealed class TypeEntry
		{
			public int RootId;
			public string Name;
			public int ZombiePoints;
			public readonly List<VariantEntry> Variants = new List<VariantEntry>();
		}
		private sealed class VariantEntry
		{
			public int ArchetypeId;
			public string Name;
			public string Label;
			public int ZombiePoints;
			public int ElitePoints;
			public bool IsBase;
		}
		private sealed class PartEntry
		{
			public ModEntityAnimationBinding Binding;
			public string Label;
			/// <summary>0=挂点附件整体（头/武器等），1=主体重动画中的单个身体轨道（身体/手臂/腿/防具层等）。</summary>
			public int Kind;
			public string TrackName;
		}
		private sealed class TuneState
		{
			public float X, Y, Rotation, Scale;
			public float SignX, SignY;
		}

		private static bool sLoaded;
		private static string sFontId;
		private static string sLogPath;
		private static object sBoard, sPreview;
		private static bool sPendingOpen, sOpen;
		private static int sTypeIndex = -1, sVariantIndex = -1, sPartIndex = -1;
		private static float sPrecision = 0.1f;
		private static string sPrecisionLabel = "0.10";
		private static int sPanelX = 10, sPanelY = 30;
		private static readonly List<TypeEntry> sTypes = new List<TypeEntry>();
		private static readonly List<VariantEntry> sVariants = new List<VariantEntry>();
		private static readonly List<PartEntry> sParts = new List<PartEntry>();
		private static readonly Dictionary<long, TuneState> sStates = new Dictionary<long, TuneState>();
		private static ModPanel sPanel;
		private static ModIconList sVariantControl;
		private static ModIconList sPartControl;
		private static bool sHighlightActive;
		private static int sHighlightRemaining;
		private static int sPartListHandle;
		private static int sVariantListHandle;
		private static string[] sPartItems = new string[0];
		private static string[] sVariantItems = new string[0];
		private static string sStatus = string.Empty;
		private static int sStatusRemaining;

		private static void Log(string theMessage)
		{
			try
			{
				if (!string.IsNullOrEmpty(sLogPath)) { Directory.CreateDirectory(Path.GetDirectoryName(sLogPath)); File.AppendAllText(sLogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + theMessage + "\r\n"); }
			}
			catch { }
		}

		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;
			string modDir = Path.Combine(Path.Combine(ModLoader.ModsDirectory ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods"), ModId));
			sLogPath = Path.Combine(modDir, "head_tuner_log.txt");
			try { ModFontDefinition font = ModFontRegistry.RegisterFontFromTrueType("NotoSerifSC-Regular.ttf", "ui", 22f); sFontId = font != null ? font.NamespacedId : null; }
			catch (Exception ex) { sFontId = null; Log("字体加载失败，回退默认字体: " + ex.Message); }
			ModStatusRegistry.RegisterStatus(new ModStatusDefinition
			{
				Id = FreezeStatusId, Name = "预览冻结", OwnerId = ModId, TargetEntity = ModStatusTarget.Zombie,
				DurationTicks = 100000, MaxStacks = 1, StackMode = ModStatusStackMode.Refresh, SpeedMultiplier = 0f
			});
			ModLevelRegistry.Register(new ModLevelDefinition
			{
				Id = SandboxLevelId, Name = "调节草坪", Category = ModLevelCategory.MiniGame,
				TemplateGameMode = (int)GameMode.GAMEMODE_CHALLENGE_WAR_AND_PEAS,
				Description = "官方动画部件可视化调节沙盒：白天前院草坪，无任何自然出怪，跳过选卡。",
				SuppressZombieWaves = true, ForceFrontLawn = true, SkipSeedSelection = true
			});
			ModMenuRegistry.RegisterItem("head_tuner.open", "动画部件可视化调节器（进入空白草坪）", OnMenuOpen, ModMenuScope.Menu);
			ModLevelEventApi.LevelStarted += OnLevelStarted;
			ModLevelEventApi.LevelWon += OnLevelEnded;
			ModLevelEventApi.LevelLost += OnLevelEnded;
			ModEvents.UpdateFrame += OnFrame;
			Log("head_tuner loaded font=" + (sFontId ?? "<default>"));
		}

		public static void OnModUnloading(ModInfo theInfo)
		{
			if (!sLoaded) return;
			ModLevelEventApi.LevelStarted -= OnLevelStarted;
			ModLevelEventApi.LevelWon -= OnLevelEnded;
			ModLevelEventApi.LevelLost -= OnLevelEnded;
			ModEvents.UpdateFrame -= OnFrame;
			CloseTuner();
			sLoaded = false;
		}

		private static void OnMenuOpen()
		{
			sPendingOpen = true;
			bool ok = false;
			try { ok = ModLevelRegistry.LaunchCustomLevel(SandboxLevelId); } catch (Exception ex) { Log("启动沙盒失败: " + ex.Message); }
			if (!ok) { sPendingOpen = false; Log("LaunchCustomLevel 返回失败"); }
		}

		private static void OnLevelStarted(object sender, ModBoardEventArgs e)
		{
			if (e == null || e.Board == null) return;
			sBoard = e.Board;
			bool isLab = string.Equals(ModLevelRegistry.CurrentLevelId, SandboxLevelId, StringComparison.OrdinalIgnoreCase);
			if (!sPendingOpen && !isLab)
			{
				if (sOpen) CloseTuner();
				return;
			}
			sPendingOpen = false;
			OpenTuner(e.Board);
		}

		private static void OnLevelEnded(object sender, ModBoardEventArgs e)
		{
			if (sOpen) CloseTuner();
			sBoard = null;
		}

		private static int AddButton(string theText, int theX, int theY, int theWidth, Action theAction)
		{
			ModCustomWidget w = ModUIWidgets.AddButton(sPanel.Handle, new ModButtonSpec
			{
				X = theX, Y = theY, Width = theWidth, Height = 32, Text = theText, OnClick = theAction, FontId = sFontId,
				HoverColor = new Sexy.SexyColor(74, 108, 132, 250), Tooltip = theText
			});
			return w != null ? w.Handle : 0;
		}

		private static void ClearWidgets()
		{
			sVariantControl = null; sPartControl = null; sVariantListHandle = 0; sPartListHandle = 0;
			if (sPanel != null) { try { ModUIApi.RemovePanel(sPanel.Handle); } catch { } sPanel = null; }
		}

		private static void OpenTuner(object theBoard)
		{
			ClearWidgets();
			RestoreHighlight();
			sBoard = theBoard; sOpen = true; sPanelX = 10; sPanelY = 30; sPrecision = 0.1f; sPrecisionLabel = "0.10";
			sStates.Clear(); sStatus = "先选僵尸类型，再选精英形态；点部位会亮品红隔离高亮约3秒"; sStatusRemaining = 300;
			DiscoverTypes();
			sTypeIndex = sTypes.Count > 0 ? 0 : -1;
			RebuildVariants();
			sVariantIndex = sVariants.Count > 0 ? 0 : -1;
			RebuildParts();
			sPartIndex = sParts.Count > 0 ? 0 : -1;
			BuildUi();
			EnsurePreviewAndApply();
		}

		private static void CloseTuner()
		{
			sOpen = false;
			ClearWidgets();
			RestoreHighlight();
			try
			{
				if (sPreview != null) { ModStatusRegistry.ClearStatuses(sPreview); ModZombieDamageApi.Damage(sPreview, 999999, ModZombieDamageKind.Special); }
			}
			catch { }
			sPreview = null; sParts.Clear(); sVariants.Clear(); sHighlightActive = false; sHighlightRemaining = 0;
		}

		private static void DiscoverTypes()
		{
			sTypes.Clear();
			try
			{
				ModZombieArchetypeDefinition[] defs = ModContentRegistry.GetZombieArchetypes();
				Dictionary<int, TypeEntry> groups = new Dictionary<int, TypeEntry>();
				for (int i = 0; i < defs.Length; i++)
				{
					ModZombieArchetypeDefinition d = defs[i];
					if (d == null || !d.IsActive) continue;
					int id = ModContentRegistry.GetZombieArchetypeId(d.NamespacedId);
					if (id < 0) continue;
					List<ModEntityAnimationBinding> bindings = ModContentRegistry.GetZombieResolvedAnimationBindings(id);
					bool hasPart = false;
					for (int b = 0; b < bindings.Count; b++) if (bindings[b] != null && !string.IsNullOrWhiteSpace(bindings[b].ParentTrack) && !string.IsNullOrWhiteSpace(bindings[b].ReanimationId)) { hasPart = true; break; }
					if (!hasPart) continue;
					// 沿 ParentArchetypeId 归并到根基础原型：一个基础类型只显示一次，全部精英变体放进形态列表。
					int rootId = id;
					HashSet<int> visited = new HashSet<int>();
					while (visited.Add(rootId))
					{
						int parentId = ModContentRegistry.GetZombieParentArchetypeId(rootId);
						if (parentId < 0) break;
						rootId = parentId;
					}
					TypeEntry group;
					if (!groups.TryGetValue(rootId, out group))
					{
						ModZombieArchetypeDefinition rootDef = ModContentRegistry.GetZombieArchetype(rootId) ?? d;
						group = new TypeEntry { RootId = rootId, Name = string.IsNullOrEmpty(rootDef.Name) ? rootDef.Id : rootDef.Name, ZombiePoints = ModContentRegistry.GetZombiePoints(id) };
						groups[rootId] = group; sTypes.Add(group);
					}
					bool isBase = id == rootId;
					string variantName = string.IsNullOrEmpty(d.Name) ? d.Id : d.Name;
					string label = "普通";
					if (!isBase)
					{
						label = variantName.StartsWith(group.Name, StringComparison.Ordinal) ? variantName.Substring(group.Name.Length) : variantName;
						label = label.TrimStart('·', ' ', '-', '_', '/');
						if (string.IsNullOrEmpty(label)) label = variantName;
					}
					bool duplicate = false;
					for (int v = 0; v < group.Variants.Count; v++) if (group.Variants[v].ArchetypeId == id) { duplicate = true; break; }
					if (duplicate) continue;
					group.Variants.Add(new VariantEntry { ArchetypeId = id, Name = variantName, Label = label, ZombiePoints = ModContentRegistry.GetZombiePoints(id), ElitePoints = d.ElitePoints, IsBase = isBase });
				}
				for (int g = 0; g < sTypes.Count; g++)
					sTypes[g].Variants.Sort((a, b) => { int c = (b.IsBase ? 1 : 0).CompareTo(a.IsBase ? 1 : 0); if (c != 0) return c; c = a.ElitePoints.CompareTo(b.ElitePoints); return c != 0 ? c : string.CompareOrdinal(a.ArchetypeId.ToString(), b.ArchetypeId.ToString()); });
			}
			catch (Exception ex) { Log("枚举僵尸原型失败: " + ex.Message); }
		}

		private static VariantEntry CurrentVariant()
		{
			if (sTypeIndex < 0 || sTypeIndex >= sTypes.Count || sVariantIndex < 0 || sVariantIndex >= sVariants.Count) return null;
			return sVariants[sVariantIndex];
		}

		private static void RebuildVariants()
		{
			sVariants.Clear();
			if (sTypeIndex < 0 || sTypeIndex >= sTypes.Count) return;
			sVariants.AddRange(sTypes[sTypeIndex].Variants);
		}

		private static void RebuildParts()
		{
			sParts.Clear();
			VariantEntry variant = CurrentVariant();
			if (variant == null) return;
			List<ModEntityAnimationBinding> bindings = ModContentRegistry.GetZombieResolvedAnimationBindings(variant.ArchetypeId);
			for (int i = 0; i < bindings.Count; i++)
			{
				ModEntityAnimationBinding b = bindings[i];
				if (b == null || string.IsNullOrWhiteSpace(b.ParentTrack) || string.IsNullOrWhiteSpace(b.ReanimationId)) continue;
				string shortReanim = b.ReanimationId;
				int colon = shortReanim.LastIndexOf(':');
				if (colon >= 0 && colon + 1 < shortReanim.Length) shortReanim = shortReanim.Substring(colon + 1);
				sParts.Add(new PartEntry { Binding = b, Kind = 0, Label = "[附件] " + shortReanim + " @ " + b.ParentTrack });
			}
			// 除整体附件（头部/武器等）外，也列出主体重动画的每一个轨道作为可调身体部位（身体、四肢、防具层、表情等）。
			for (int bi = 0; bi < bindings.Count; bi++)
			{
				ModEntityAnimationBinding body = bindings[bi];
				if (body == null || !string.IsNullOrWhiteSpace(body.ParentTrack) || string.IsNullOrWhiteSpace(body.ReanimationId)) continue;
				string[] tracks;
				try { tracks = ModAnimTrackApi.GetAnimationTrackNames(body.ReanimationId); } catch { tracks = null; }
				if (tracks == null) continue;
				for (int ti = 0; ti < tracks.Length; ti++)
				{
					string tn = tracks[ti];
					if (string.IsNullOrWhiteSpace(tn)) continue;
					sParts.Add(new PartEntry { Kind = 1, TrackName = tn, Label = "[身体] " + tn });
				}
				break;
			}
		}

		private static long StateKey(int theVariantIndex, int thePartIndex)
		{
			int archId = theVariantIndex >= 0 && theVariantIndex < sVariants.Count ? sVariants[theVariantIndex].ArchetypeId : 0;
			return ((long)archId << 32) | (uint)thePartIndex;
		}

		private static TuneState GetState(int theVariantIndex, int thePartIndex)
		{
			long key = StateKey(theVariantIndex, thePartIndex);
			TuneState st;
			if (sStates.TryGetValue(key, out st) && st != null) return st;
			if (thePartIndex < 0 || thePartIndex >= sParts.Count) return null;
			PartEntry part = sParts[thePartIndex];
			if (part.Kind == 1)
			{
				st = new TuneState { X = 0f, Y = 0f, Rotation = 0f, Scale = 1f, SignX = 1f, SignY = 1f };
				sStates[key] = st; return st;
			}
			ModEntityAnimationBinding theBinding = part.Binding;
			float mag = Math.Abs(theBinding.ScaleX);
			if (mag < 0.0001f) mag = Math.Abs(theBinding.ScaleY);
			if (mag < 0.0001f) mag = 1f;
			st = new TuneState
			{
				X = theBinding.OffsetX, Y = theBinding.OffsetY, Rotation = theBinding.RotationDegrees,
				Scale = Math.Max(0.05f, Math.Min(3f, mag)),
				SignX = theBinding.ScaleX < 0f ? -1f : 1f, SignY = theBinding.ScaleY < 0f ? -1f : 1f
			};
			sStates[key] = st; return st;
		}

		private static TuneState CurrentState()
		{
			if (sTypeIndex < 0 || sPartIndex < 0 || sPartIndex >= sParts.Count) return null;
			return GetState(sVariantIndex, sPartIndex);
		}

		private static void BuildUi()
		{
			// 使用新 ModUI 保留面板：面板自己负责背景/边框/层级/指针分发，不再订阅 UIDraw 手工画整个面板或使用旧 AddList/AddButton 门面。
			sPanel = ModUIApi.AddPanel(new ModPanelSpec
			{
				Id = "head_tuner.panel", Title = "", X = sPanelX, Y = sPanelY, Width = PanelW, Height = PanelH,
				Layer = ModUILayer.AboveDialogs, Lifecycle = ModUILifecycle.Level, ClipContent = true,
				CloseOnEscape = false, CloseOnBack = false, CloseOnOutsideClick = false,
				Draggable = true, // 按住标题栏/面板空白边框即可自由拖动；按钮、列表仍各自响应点击与滑动。
				// 面板位置/文字每帧随指针与状态变化，直接写入本帧命令批次即可，不走离屏 RenderTarget 缓存，避免拖动时缓存切换污染主画面。
				CacheToRenderTarget = false,
				BackgroundColor = new Sexy.SexyColor(18, 26, 36, 236), BorderColor = new Sexy.SexyColor(120, 190, 235, 255),
				FontId = sFontId, OnDraw = delegate(ModPanel panel, ModDrawContext draw) { DrawTunerChrome(panel); }
			});
			int px = 0, py = 0, x0 = px + 10, btnW = 108, gap = 6;
			sVariantItems = BuildVariantItems();
			sVariantControl = ModUIWidgets.AddIconList(sPanel.Handle, new ModIconListSpec
			{
				X = px + 194, Y = py + 50, Width = 130, Height = 160, RowHeight = 32, Title = "精英形态", FontId = sFontId,
				SelectedIndex = sVariantIndex, ShowScrollbar = true,
				Items = MakeIconItems(sVariantItems),
				OnSelect = delegate(int index, ModIconListItem item) { OnSelectVariant(index); }
			});
			sVariantListHandle = sVariantControl != null ? sVariantControl.Widget.Handle : 0;
			string[] partItems = BuildPartItems();
			sPartItems = partItems;
			sPartControl = ModUIWidgets.AddIconList(sPanel.Handle, new ModIconListSpec
			{
				X = px + 328, Y = py + 50, Width = 142, Height = 160, RowHeight = 32, Title = "可调部位", FontId = sFontId,
				SelectedIndex = sPartIndex, ShowScrollbar = true,
				Items = MakeIconItems(partItems),
				OnSelect = delegate(int index, ModIconListItem item) { OnSelectPart(index); }
			});
			sPartListHandle = sPartControl != null ? sPartControl.Widget.Handle : 0;
			// 僵尸类型列表放在最左列；标签绘制由 DrawTunerChrome 完成。
			string[] typeItems = new string[Math.Max(1, sTypes.Count)];
			if (sTypes.Count == 0) typeItems[0] = "（无可调僵尸）";
			else for (int i = 0; i < sTypes.Count; i++) typeItems[i] = sTypes[i].Name;
			ModUIWidgets.AddIconList(sPanel.Handle, new ModIconListSpec
			{
				X = x0, Y = py + 50, Width = 180, Height = 160, RowHeight = 32, Title = "僵尸类型", FontId = sFontId,
				SelectedIndex = sTypeIndex, ShowScrollbar = true, Items = MakeIconItems(typeItems),
				OnSelect = delegate(int index, ModIconListItem item) { OnSelectType(index); }
			});
			int y = py + 216;
			string[] precisionLabels = { "精度 0.01", "精度 0.05", "精度 0.10", "精度 1.00" };
			float[] precisionValues = { 0.01f, 0.05f, 0.1f, 1f };
			string[] precisionText = { "0.01", "0.05", "0.10", "1.00" };
			for (int i = 0; i < 4; i++)
			{
				int idx = i;
				AddButton(precisionLabels[i], x0 + (btnW + gap) * i, y, btnW, delegate
				{
					sPrecision = precisionValues[idx]; sPrecisionLabel = precisionText[idx];
					sStatus = "步进精度已切换为 " + sPrecisionLabel; sStatusRemaining = 180;
					if (sPanel != null) sPanel.Invalidate();
				});
			}
			y += 38;
			AddButton("X  -", x0, y, btnW, delegate { Adjust(0, -1); });
			AddButton("X  +", x0 + (btnW + gap), y, btnW, delegate { Adjust(0, 1); });
			AddButton("Y  -", x0 + (btnW + gap) * 2, y, btnW, delegate { Adjust(1, -1); });
			AddButton("Y  +", x0 + (btnW + gap) * 3, y, btnW, delegate { Adjust(1, 1); });
			y += 38;
			AddButton("旋转 -", x0, y, btnW, delegate { Adjust(2, -1); });
			AddButton("旋转 +", x0 + (btnW + gap), y, btnW, delegate { Adjust(2, 1); });
			AddButton("缩放 -", x0 + (btnW + gap) * 2, y, btnW, delegate { Adjust(3, -1); });
			AddButton("缩放 +", x0 + (btnW + gap) * 3, y, btnW, delegate { Adjust(3, 1); });
			y += 38;
			AddButton("重置当前", x0, y, btnW, ResetCurrent);
			AddButton("重新高亮", x0 + (btnW + gap), y, btnW, HighlightSelected);
			AddButton("输出参数", x0 + (btnW + gap) * 2, y, btnW, OutputCurrent);
			AddButton("关闭面板", x0 + (btnW + gap) * 3, y, btnW, CloseTuner);
			y += 38;
			AddButton("左移", x0, y, 54, delegate { MovePanel(-24, 0); });
			AddButton("右移", x0 + 60, y, 54, delegate { MovePanel(24, 0); });
			AddButton("上移", x0 + 120, y, 54, delegate { MovePanel(0, -24); });
			AddButton("下移", x0 + 180, y, 54, delegate { MovePanel(0, 24); });
			AddButton("重新定位预览", x0 + 242, y, 130, delegate { EnsurePreviewAndApply(); });
			AddButton("恢复原色", x0 + 378, y, 90, delegate { RestoreHighlight(); sStatus = "已恢复部位原色"; sStatusRemaining = 180; });
		}

		private static List<ModIconListItem> MakeIconItems(string[] labels)
		{
			List<ModIconListItem> items = new List<ModIconListItem>();
			if (labels != null) for (int i = 0; i < labels.Length; i++) items.Add(new ModIconListItem { Title = labels[i] ?? string.Empty, Data = i });
			return items;
		}

		private static string[] BuildPartItems()
		{
			string[] items = new string[Math.Max(1, sParts.Count)];
			if (sParts.Count == 0) items[0] = "（无可调部位）";
			else for (int i = 0; i < sParts.Count; i++) items[i] = sParts[i].Label;
			return items;
		}

		private static string[] BuildVariantItems()
		{
			string[] items = new string[Math.Max(1, sVariants.Count)];
			if (sVariants.Count == 0) items[0] = "（无形态）";
			else for (int i = 0; i < sVariants.Count; i++) items[i] = sVariants[i].Label;
			return items;
		}

		private static void RefreshVariantListInPlace()
		{
			sVariantItems = BuildVariantItems();
			if (sVariantControl != null) { sVariantControl.Spec.SelectedIndex = sVariantIndex; sVariantControl.Spec.Items.Clear(); sVariantControl.Spec.Items.AddRange(MakeIconItems(sVariantItems)); sVariantControl.Widget.Invalidate(); }
		}

		/// <summary>原地更新部位列表内容并重置滚动；不重建 widget，避免在触摸按下回调中破坏列表拖动捕获导致无法滑动。</summary>
		private static void RefreshPartListInPlace()
		{
			sPartItems = BuildPartItems();
			if (sPartControl != null) { sPartControl.Spec.SelectedIndex = sPartIndex; sPartControl.Spec.Items.Clear(); sPartControl.Spec.Items.AddRange(MakeIconItems(sPartItems)); sPartControl.Widget.Invalidate(); }
		}

		private static void MovePanel(int theDeltaX, int theDeltaY)
		{
			// 拖动由 ModUI 直接更新面板位置；按钮微调前先从面板真实位置同步，避免拖动后点方向键跳回旧坐标。
			if (sPanel != null) { sPanelX = sPanel.Rect.X; sPanelY = sPanel.Rect.Y; }
			int sw = ModDrawApi.ScreenWidth, sh = ModDrawApi.ScreenHeight;
			if (sw <= 0) sw = 800;
			if (sh <= 0) sh = 600;
			sPanelX = Math.Max(0, Math.Min(Math.Max(0, sw - PanelW), sPanelX + theDeltaX));
			sPanelY = Math.Max(0, Math.Min(Math.Max(0, sh - PanelH), sPanelY + theDeltaY));
			if (sPanel != null) { sPanel.Move(sPanelX, sPanelY); sPanel.Invalidate(); } else BuildUi();
		}

		private static void OnSelectType(int theIndex)
		{
			if (theIndex < 0 || theIndex >= sTypes.Count) return;
			RestoreHighlight(); sTypeIndex = theIndex; RebuildVariants(); sVariantIndex = sVariants.Count > 0 ? 0 : -1;
			RebuildParts(); sPartIndex = sParts.Count > 0 ? 0 : -1;
			RefreshVariantListInPlace(); RefreshPartListInPlace(); EnsurePreviewAndApply();
		}

		private static void OnSelectVariant(int theIndex)
		{
			if (theIndex < 0 || theIndex >= sVariants.Count) return;
			RestoreHighlight(); sVariantIndex = theIndex; RebuildParts(); sPartIndex = sParts.Count > 0 ? 0 : -1;
			RefreshPartListInPlace(); EnsurePreviewAndApply();
		}

		private static void OnSelectPart(int theIndex)
		{
			if (theIndex < 0 || theIndex >= sParts.Count) return;
			sPartIndex = theIndex; HighlightSelected();
		}

		private static void EnsurePreviewAndApply()
		{
			if (!sOpen || sBoard == null || sTypeIndex < 0 || sTypeIndex >= sTypes.Count) return;
			VariantEntry variant = CurrentVariant();
			if (variant == null) return;
			int id = variant.ArchetypeId;
			try
			{
				if (sPreview != null)
				{
					ModZombieView[] views = ModSceneApi.GetZombies(sBoard);
					for (int i = 0; i < views.Length; i++)
					{
						if (!views[i].IsValid || !ReferenceEquals(views[i].Zombie, sPreview)) continue;
						if (views[i].ArchetypeId != id) views[i].Transform(id, true, true);
						ModStatusRegistry.ApplyStatus(sPreview, FreezeStatusId, 100000);
						ApplyAllParts(); HighlightSelected(); return;
					}
				}
				object z = ModContentRegistry.SpawnZombieAt(sBoard, 2, 700, id);
				if (z == null) { sStatus = "预览生成失败"; sStatusRemaining = 180; return; }
				sPreview = z;
				ModStatusRegistry.ApplyStatus(sPreview, FreezeStatusId, 100000);
				ApplyAllParts(); HighlightSelected();
			}
			catch (Exception ex) { Log("预览生成异常: " + ex.Message); sStatus = "预览异常，详见日志"; sStatusRemaining = 180; }
		}

		private static void ApplyAllParts()
		{
			if (sPreview == null) return;
			for (int i = 0; i < sParts.Count; i++)
			{
				ModEntityAnimationBinding b = sParts[i].Binding;
				PartEntry part = sParts[i];
				TuneState st = GetState(sVariantIndex, i);
				if (part.Kind == 1) ModAnimTrackApi.SetPrimaryTrackTransform(sPreview, part.TrackName, st.X, st.Y, st.Rotation, st.SignX * st.Scale, st.SignY * st.Scale);
				else ModEntityAnimationApi.SetAttachmentTransform(sPreview, part.Binding.ParentTrack, st.X, st.Y, st.Rotation, st.SignX * st.Scale, st.SignY * st.Scale);
			}
		}

		private static void Adjust(int theAxis, int theSign)
		{
			TuneState st = CurrentState();
			if (st == null) { sStatus = "请先选择僵尸类型与部位"; sStatusRemaining = 180; return; }
			float delta = sPrecision * Math.Sign(theSign);
			string axisName = theAxis == 0 ? "X" : (theAxis == 1 ? "Y" : (theAxis == 2 ? "旋转" : "缩放"));
			if (theAxis == 0) st.X += delta;
			else if (theAxis == 1) st.Y += delta;
			else if (theAxis == 2) st.Rotation += delta;
			else st.Scale = Math.Max(0.05f, Math.Min(3f, st.Scale + delta));
			ApplyAllParts();
			sStatus = axisName + " " + (delta >= 0 ? "+" : "") + delta.ToString("0.###", CultureInfo.InvariantCulture) + " 已实时应用";
			sStatusRemaining = 180;
		}

		private static void ResetCurrent()
		{
			if (sTypeIndex < 0 || sPartIndex < 0 || sPartIndex >= sParts.Count) return;
			if (sPreview != null) RestoreHighlight();
			if (sParts[sPartIndex].Kind == 1 && sPreview != null) ModAnimTrackApi.ResetPrimaryTrackTransform(sPreview, sParts[sPartIndex].TrackName);
			sStates.Remove(StateKey(sVariantIndex, sPartIndex));
			ApplyAllParts();
			sStatus = "已恢复为原型定义默认值"; sStatusRemaining = 180;
		}

		private static void RestoreHighlight()
		{
			if (sHighlightActive && sPreview != null)
			{
				try { ModAnimTrackApi.EndPartHighlight(sPreview); } catch { }
			}
			sHighlightActive = false; sHighlightRemaining = 0;
		}

		private static void HighlightSelected()
		{
			RestoreHighlight();
			if (!sOpen || sPreview == null || sPartIndex < 0 || sPartIndex >= sParts.Count) return;
			PartEntry part = sParts[sPartIndex];
			try
			{
				// 黑色/纯色乘法容易被原图深色像素淹没：改为“隔离 + 高饱和荧光品红”3秒，其余所有身体部位暂时隐藏，只留下选中部位，极醒目。
				string shownTrack = part.Kind == 1 ? part.TrackName : part.Binding.ParentTrack;
				bool ok = ModAnimTrackApi.BeginPartHighlight(sPreview, shownTrack, part.Kind == 0, new Sexy.SexyColor(255, 0, 210, 255));
				if (ok)
				{
					sHighlightActive = true;
					sHighlightRemaining = HighlightTicks;
					sStatus = "已隔离高亮选中部位约3秒：亮品红（" + shownTrack + "）"; sStatusRemaining = HighlightTicks;
				}
			}
			catch { }
		}

		private static void OutputCurrent()
		{
			TuneState st = CurrentState();
			if (st == null) { sStatus = "没有可输出的部位参数"; sStatusRemaining = 180; return; }
			PartEntry part = sParts[sPartIndex];
			ModEntityAnimationBinding b = part.Binding;
			VariantEntry variant = CurrentVariant();
			string variantLabel = variant != null ? variant.Label : "-";
			int zombiePoints = variant != null ? variant.ZombiePoints : 0;
			int elitePoints = variant != null ? variant.ElitePoints : 0;
			string sx = (st.SignX * st.Scale).ToString("0.####", CultureInfo.InvariantCulture);
			string sy = (st.SignY * st.Scale).ToString("0.####", CultureInfo.InvariantCulture);
			string source = part.Kind == 1 ? "TrackName=\"" + part.TrackName + "\"" : "ReanimationId=\"" + b.ReanimationId + "\", ParentTrack=\"" + b.ParentTrack + "\"";
			string pointsText = variant != null && !variant.IsBase ? "精英点数=" + elitePoints : "僵尸点数=" + zombiePoints;
			string line = "[" + sTypes[sTypeIndex].Name + " / " + variantLabel + " | " + pointsText + "] " + sParts[sPartIndex].Label
				+ " => OffsetX = " + st.X.ToString("0.####", CultureInfo.InvariantCulture)
				+ ", OffsetY = " + st.Y.ToString("0.####", CultureInfo.InvariantCulture)
				+ ", RotationDegrees = " + st.Rotation.ToString("0.####", CultureInfo.InvariantCulture) + "f"
				+ ", ScaleX = " + sx + "f, ScaleY = " + sy + "f"
				+ "  (" + source + ")";
			Log("调整输出: " + line);
			try
			{
				string outPath = Path.Combine(Path.GetDirectoryName(sLogPath), "head_tuner_values.txt");
				Directory.CreateDirectory(Path.GetDirectoryName(outPath));
				File.AppendAllText(outPath, line + "\r\n");
			}
			catch { }
			sStatus = "已输出到 head_tuner_log.txt / head_tuner_values.txt"; sStatusRemaining = 240;
		}

		private static void OnFrame(object sender, ModFrameEventArgs e)
		{
			if (!sOpen) return;
			if (sHighlightRemaining > 0)
			{
				sHighlightRemaining--;
				if (sHighlightRemaining <= 0) RestoreHighlight();
			}
			if (sStatusRemaining > 0) { sStatusRemaining--; if (sPanel != null) sPanel.Invalidate(); }
		}

		// 新 ModUI 面板的内容层：背景/边框由 ModUI 绘制，本回调只画标题、参数行、状态与列表列标题。
		private static void DrawTunerChrome(ModPanel panel)
		{
			if (panel == null) return;
			try
			{
				int px = panel.Rect.X, py = panel.Rect.Y;
				VariantEntry cv = CurrentVariant();
				string header = "动画部件调节器";
				if (cv != null && sTypeIndex >= 0 && sTypeIndex < sTypes.Count)
					header = cv.IsBase
						? sTypes[sTypeIndex].Name + " | 僵尸点=" + cv.ZombiePoints
						: sTypes[sTypeIndex].Name + "·" + cv.Label + " | 精英点=" + cv.ElitePoints;
				ModDrawApi.DrawText(header, px + 10, py + 6, new Sexy.SexyColor(255, 232, 140, 255), Sexy.TodLib.DrawStringJustification.DS_ALIGN_LEFT, 1f, sFontId);
				TuneState st = CurrentState();
				string line1;
				if (st == null) line1 = "当前：未选择可调部位   精度=" + sPrecisionLabel;
				else
				{
					line1 = "X=" + st.X.ToString("0.####", CultureInfo.InvariantCulture) + "  Y=" + st.Y.ToString("0.####", CultureInfo.InvariantCulture)
						+ "  旋转=" + st.Rotation.ToString("0.####", CultureInfo.InvariantCulture) + "°  缩放=" + st.Scale.ToString("0.####", CultureInfo.InvariantCulture)
						+ "  精度=" + sPrecisionLabel + "  " + (sPartIndex >= 0 && sPartIndex < sParts.Count && sParts[sPartIndex].Kind == 1 ? "类型=身体轨道" : "类型=附件整体");
				}
				ModDrawApi.DrawText(line1, px + 10, py + 30, new Sexy.SexyColor(220, 245, 255, 255), Sexy.TodLib.DrawStringJustification.DS_ALIGN_LEFT, 1f, sFontId);
				if (!string.IsNullOrEmpty(sStatus))
					ModDrawApi.DrawText(sStatus, px + 10, py + PanelH - 24, new Sexy.SexyColor(170, 230, 180, 255), Sexy.TodLib.DrawStringJustification.DS_ALIGN_LEFT, 1f, sFontId);
			}
			catch { }
		}

	}
}
