// ============================================================================
// 官方示例 MOD「防具 API 示例」（id: armor_demo）
//
// 纯事件 + 公共 API（Lawn.Modding），不引用任何游戏 internal 类型，也不需要任何
// 额外美术 / 音频 / 配置文件；Visual 一律为 null（纯数值防具，不换图、不挂轨道）。
//
// 演示内容：
//   1. 注册两件 ModArmorDefinition：
//        · Head 槽「铁卫头盔」armor_demo:iron_helm    120 HP，三档：<60% → 1 档，<25% → 2 档
//        · Hand 槽「铁皮圆盾」armor_demo:iron_buckler  80 HP，两档：<50% → 1 档
//   2. ModArmorBehaviour 子类（DemoArmorBehaviour）演示 OnEquip / OnStateChange / OnBreak。
//   3. 订阅 ModArmorEvents 的 4 个事件并写示例日志；菜单里可退订 / 重新订阅，
//      热重载时 OnModUnloading 也会显式退订。
//   4. 注册僵尸原型 armor_demo:demo_guard（普通僵尸底子），声明 ArmorHeadId / ArmorHandId，
//      刷出时由引擎自动把两件防具挂到同一只僵尸上（先 Head 后 Hand）。
//   5. 游戏内 MOD 菜单（6 项）：召唤戴甲僵尸 / 给场上僵尸 EquipToSlot 补装 /
//      对戴甲僵尸造成 45 伤害 / 查看 HP 与档位 / RemoveArmor(Scripted) 卸下 /
//      退订·重订 4 个防具事件。
//
// 示例日志：<Mods>/armor_demo/armor_demo_log.txt（同时 Console.WriteLine("[armor_demo] ...")）。
// 引擎自身还会把注册、失败原因等写入 mods_log.txt 的 [Armor] 行。
// 观察步骤与预期日志顺序见同目录 README.md。
//
// 入口约定：程序集内 public static void OnModLoaded(ModInfo) 由 ModLoader 反射调用；
// public static void OnModUnloading(ModInfo) 由 ModHotReloader 在热重载卸载旧版本时调用。
// 本引擎没有 [ModEntry] / [ModMenu] 特性；菜单通过 ModMenuRegistry.RegisterItem 登记。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using Lawn.Modding;

namespace ArmorDemo
{
	/// <summary>防具 API 示例入口与菜单动作。</summary>
	public static class ArmorDemoMod
	{
		private const string ModIdFallback = "armor_demo";
		private const string LogFileName = "armor_demo_log.txt";

		// 防具本地 Id（注册后 NamespacedId = owner:local，即 armor_demo:iron_helm / armor_demo:iron_buckler）。
		private const string HeadArmorLocalId = "iron_helm";
		private const string HandArmorLocalId = "iron_buckler";
		private const string ArchetypeLocalId = "demo_guard";

		// 菜单测试用：每次点击对每只戴示例防具的僵尸造成 45 点 Generic 伤害；在 row=2 召唤示例僵尸。
		private const int DemoTestDamage = 45;
		private const int DemoTestRow = 2;

		private static bool sLoaded;
		private static bool sArmorEventsHooked;
		private static string sLogPath;
		private static string sHeadArmorId;
		private static string sHandArmorId;
		private static int sArchetypeId = -1;
		private static object sCurrentBoard;

		/// <summary>ModLoader 入口：注册防具、原型、事件与菜单。</summary>
		public static void OnModLoaded(ModInfo theInfo)
		{
			if (sLoaded) return;
			sLoaded = true;

			string modsRoot = ModLoader.ModsDirectory;
			if (string.IsNullOrEmpty(modsRoot)) modsRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
			sLogPath = Path.Combine(modsRoot, theInfo != null ? theInfo.Id : ModIdFallback, LogFileName);

			// ---------- 1. 注册两件纯数值防具（Visual = null） ----------
			// ModArmorRegistry.RegisterArmor 仅在 Visual != null 时才要求 TrackName / TrackPrefix；
			// Visual=null 合法：不换图、不改动画轨道，只做伤害吸收与状态档行为。
			// States[0] 必须是满血档且 ThresholdFraction=1；后续阈值严格降序且位于 (0,1]。
			// ImageId 留空 = 该档不换图（本例没有额外美术资源）。
			ModArmorDefinition headDef = new ModArmorDefinition();
			headDef.Id = HeadArmorLocalId;
			headDef.Name = "铁卫头盔";
			headDef.Description = "Head 槽示例防具：120 HP；HP 分数 <60% 进入 1 档，<25% 进入 2 档；纯数值、无视觉。";
			headDef.Slot = ModArmorSlot.Head;
			headDef.Health = 120;
			headDef.States = new List<ModArmorState>
			{
				new ModArmorState { ThresholdFraction = 1f, ImageId = string.Empty },
				new ModArmorState { ThresholdFraction = 0.6f, ImageId = string.Empty },
				new ModArmorState { ThresholdFraction = 0.25f, ImageId = string.Empty }
			};
			headDef.Visual = null; // 明确省略视觉：无 TrackName / TrackPrefix，不依赖任何美术文件
			headDef.Stealable = false;
			headDef.BreakParticleId = string.Empty; // 不配置破损粒子，无需注册粒子资源
			headDef.BreakSoundId = string.Empty;    // 不配置破损音效，无需注册音效资源
			headDef.Behaviour = new DemoArmorBehaviour("铁卫头盔");
			ModArmorDefinition registeredHead = ModArmorRegistry.RegisterArmor(headDef);
			sHeadArmorId = registeredHead.NamespacedId;

			ModArmorDefinition handDef = new ModArmorDefinition();
			handDef.Id = HandArmorLocalId;
			handDef.Name = "铁皮圆盾";
			handDef.Description = "Hand 槽示例防具：80 HP；HP 分数 <50% 进入 1 档；纯数值、无视觉。";
			handDef.Slot = ModArmorSlot.Hand;
			handDef.Health = 80;
			handDef.States = new List<ModArmorState>
			{
				new ModArmorState { ThresholdFraction = 1f, ImageId = string.Empty },
				new ModArmorState { ThresholdFraction = 0.5f, ImageId = string.Empty }
			};
			handDef.Visual = null;
			handDef.Stealable = false;
			handDef.BreakParticleId = string.Empty;
			handDef.BreakSoundId = string.Empty;
			handDef.Behaviour = new DemoArmorBehaviour("铁皮圆盾");
			ModArmorDefinition registeredHand = ModArmorRegistry.RegisterArmor(handDef);
			sHandArmorId = registeredHand.NamespacedId;

			WriteLog("已注册 Head 防具「" + registeredHead.Name + "」" + registeredHead.NamespacedId + " HP=" + registeredHead.Health + " 状态档=" + registeredHead.States.Count + " Visual=" + (registeredHead.Visual == null ? "null（纯数值，不依赖美术/轨道）" : "非空"));
			WriteLog("已注册 Hand 防具「" + registeredHand.Name + "」" + registeredHand.NamespacedId + " HP=" + registeredHand.Health + " 状态档=" + registeredHand.States.Count + " Visual=" + (registeredHand.Visual == null ? "null（纯数值，不依赖美术/轨道）" : "非空"));

			// ---------- 2. 注册带声明式防具的僵尸原型（刷出时自动两槽挂装） ----------
			ModZombieArchetypeDefinition guard = new ModZombieArchetypeDefinition();
			guard.Id = ArchetypeLocalId;
			guard.Name = "示例·戴甲僵尸";
			guard.BaseZombieType = 0; // 普通僵尸底子（不带原版铁桶/铁栅门，避免与原版护具混淆）
			guard.ElitePoints = 0;    // 仅作示例，不计精英点数
			guard.HealthScale = 1f;
			guard.SpeedScale = 1f;
			guard.ArmorHeadId = HeadArmorLocalId; // 本地 Id：引擎按原型 owner 自动补全为 armor_demo:iron_helm
			guard.ArmorHandId = HandArmorLocalId; // → armor_demo:iron_buckler
			guard.Description = "防具 API 示例用普通僵尸：刷出时由 ArmorHeadId/ArmorHandId 自动装备铁卫头盔与铁皮圆盾（纯数值防具，无视觉替换）。";
			sArchetypeId = ModContentRegistry.RegisterZombieArchetype(guard);
			WriteLog("已注册僵尸原型「" + guard.Name + "」archetypeId=" + sArchetypeId + "（BaseZombieType=0 普通僵尸，ElitePoints=0；ArmorHeadId=" + guard.ArmorHeadId + " → " + sHeadArmorId + "；ArmorHandId=" + guard.ArmorHandId + " → " + sHandArmorId + "）");

			// ---------- 3. 订阅 4 个防具事件 + 关卡事件（缓存 Board 供菜单动作使用） ----------
			SubscribeArmorEvents();
			ModLevelEventApi.LevelStarted += OnLevelStarted;
			ModLevelEventApi.LevelLoaded += OnLevelStarted;
			ModLevelEventApi.LevelWon += OnLevelEnded;
			ModLevelEventApi.LevelLost += OnLevelEnded;

			// ---------- 4. 注册游戏内 MOD 菜单 ----------
			// 详情面板会给标签自动加「(内) 」前缀；这里用短标签避免按钮文字溢出。
			ModMenuRegistry.RegisterItem("armor_demo.spawn_guard", "召唤戴甲僵尸(自动挂装)", delegate { SpawnDemoGuard(); }, ModMenuScope.InGame);
			ModMenuRegistry.RegisterItem("armor_demo.equip_field", "给场上僵尸补装防具", delegate { EquipDemoArmorToFieldZombies(); }, ModMenuScope.InGame);
			ModMenuRegistry.RegisterItem("armor_demo.damage", "45 伤害测试(吸收/降档/破甲)", delegate { DamageDemoZombies(); }, ModMenuScope.InGame);
			ModMenuRegistry.RegisterItem("armor_demo.status", "查看场上防具 HP/档位", delegate { ShowDemoArmorStatus(); }, ModMenuScope.InGame);
			ModMenuRegistry.RegisterItem("armor_demo.unequip", "卸下示例防具(Scripted)", delegate { RemoveDemoArmorFromFieldZombies(); }, ModMenuScope.InGame);
			ModMenuRegistry.RegisterItem("armor_demo.toggle_events", "退订/重订防具事件", delegate { ToggleArmorEventLog(); }, ModMenuScope.InGame);

			WriteLog("已加载：Head=" + sHeadArmorId + "（120HP/3 档）、Hand=" + sHandArmorId + "（80HP/2 档）、僵尸原型「" + guard.Name + "」archetypeId=" + sArchetypeId + "；已订阅 4 个防具事件（ArmorEquipped/ArmorAbsorbed/ArmorStateChanged/ArmorBroken）与 4 个关卡事件；已登记 6 个游戏内菜单项；示例日志=" + sLogPath);
		}

		/// <summary>热重载卸载旧版本时由 ModHotReloader 调用：显式退订事件（防具定义/原型由热重载流程按 owner 清理）。</summary>
		public static void OnModUnloading(ModInfo theInfo)
		{
			if (!sLoaded) return;
			UnsubscribeArmorEvents();
			ModLevelEventApi.LevelStarted -= OnLevelStarted;
			ModLevelEventApi.LevelLoaded -= OnLevelStarted;
			ModLevelEventApi.LevelWon -= OnLevelEnded;
			ModLevelEventApi.LevelLost -= OnLevelEnded;
			sCurrentBoard = null;
			WriteLog("OnModUnloading：已显式退订 4 个防具事件与 4 个关卡事件；防具定义与僵尸原型由热重载流程按 owner 自动清理。");
			sLoaded = false;
		}

		// ================= 防具事件订阅 / 退订 =================

		private static void SubscribeArmorEvents()
		{
			if (sArmorEventsHooked) return;
			ModArmorEvents.ArmorEquipped += OnArmorEquipped;
			ModArmorEvents.ArmorAbsorbed += OnArmorAbsorbed;
			ModArmorEvents.ArmorStateChanged += OnArmorStateChanged;
			ModArmorEvents.ArmorBroken += OnArmorBroken;
			sArmorEventsHooked = true;
		}

		private static void UnsubscribeArmorEvents()
		{
			if (!sArmorEventsHooked) return;
			ModArmorEvents.ArmorEquipped -= OnArmorEquipped;
			ModArmorEvents.ArmorAbsorbed -= OnArmorAbsorbed;
			ModArmorEvents.ArmorStateChanged -= OnArmorStateChanged;
			ModArmorEvents.ArmorBroken -= OnArmorBroken;
			sArmorEventsHooked = false;
		}

		/// <summary>菜单切换：退订后 Armor* 事件不再写入示例日志，但 Behaviour 回调不受影响；再次点击重新订阅。</summary>
		private static void ToggleArmorEventLog()
		{
			if (sArmorEventsHooked)
			{
				UnsubscribeArmorEvents();
				WriteLog("已手动退订 4 个防具事件（ArmorEquipped/ArmorAbsorbed/ArmorStateChanged/ArmorBroken）。之后伤害/破甲仍会触发 Behaviour.OnStateChange/OnBreak 日志，但不再出现「事件 Armor*」行；再次点本项可重新订阅。");
			}
			else
			{
				SubscribeArmorEvents();
				WriteLog("已重新订阅 4 个防具事件：后续防具事件会再次写入「事件 Armor*」行。");
			}
		}

		// 事件签名是 Action<T>（单参数），不是 EventHandler<T>；异常由 ModArmorEvents.SafeInvoke 逐个隔离。
		private static void OnArmorEquipped(ModArmorEventArgs theArgs)
		{
			if (theArgs == null) return;
			WriteLog("事件 ArmorEquipped: armor=" + theArgs.ArmorId + " slot=" + theArgs.Slot + " zombie=" + DescribeZombie(theArgs.Zombie) + " HP " + theArgs.HealthBefore + " -> " + theArgs.HealthAfter + OwnTag(theArgs.ArmorId));
		}

		private static void OnArmorAbsorbed(ModArmorDamageEventArgs theArgs)
		{
			if (theArgs == null) return;
			WriteLog("事件 ArmorAbsorbed: armor=" + theArgs.ArmorId + " slot=" + theArgs.Slot + " zombie=" + DescribeZombie(theArgs.Zombie) + " 吸收=" + theArgs.Absorbed + " 溢出=" + theArgs.Overflow + " HP " + theArgs.HealthBefore + " -> " + theArgs.HealthAfter + " flags=" + theArgs.DamageFlags + OwnTag(theArgs.ArmorId));
		}

		private static void OnArmorStateChanged(ModArmorStateEventArgs theArgs)
		{
			if (theArgs == null) return;
			WriteLog("事件 ArmorStateChanged: armor=" + theArgs.ArmorId + " slot=" + theArgs.Slot + " zombie=" + DescribeZombie(theArgs.Zombie) + " 档位 " + theArgs.OldState + " -> " + theArgs.NewState + " HP=" + theArgs.HealthAfter + OwnTag(theArgs.ArmorId));
		}

		private static void OnArmorBroken(ModArmorBrokenEventArgs theArgs)
		{
			if (theArgs == null) return;
			WriteLog("事件 ArmorBroken: armor=" + theArgs.ArmorId + " slot=" + theArgs.Slot + " zombie=" + DescribeZombie(theArgs.Zombie) + " 原因=" + theArgs.Reason + " 剩余HP=" + theArgs.HealthAfter + OwnTag(theArgs.ArmorId));
		}

		private static string OwnTag(string theArmorId)
		{
			return IsDemoArmorId(theArmorId) ? " [本示例]" : string.Empty;
		}

		// ================= 关卡事件：缓存 / 清空当前 Board =================

		private static void OnLevelStarted(object sender, ModBoardEventArgs e)
		{
			sCurrentBoard = e != null ? e.Board : null;
			if (sCurrentBoard != null) WriteLog("已缓存当前棋盘：level=" + e.Level + "（现在可以用菜单召唤/测试防具）");
		}

		private static void OnLevelEnded(object sender, ModBoardEventArgs e)
		{
			sCurrentBoard = null;
		}

		// ================= 菜单动作 =================

		private static bool EnsureInLevel(string theAction)
		{
			if (sCurrentBoard != null) return true;
			Log("菜单「" + theAction + "」跳过：当前不在关卡中（请先进入一个关卡，再打开 MOD 菜单）");
			return false;
		}

		/// <summary>通过 ModContentRegistry.SpawnZombie 刷出原型；ArmorHeadId/ArmorHandId 由引擎自动挂装。</summary>
		private static void SpawnDemoGuard()
		{
			if (!EnsureInLevel("召唤戴甲僵尸")) return;
			if (sArchetypeId < 0)
			{
				Log("召唤失败：示例僵尸原型未注册（archetypeId=" + sArchetypeId + "）");
				return;
			}
			object zombie = ModContentRegistry.SpawnZombie(sCurrentBoard, DemoTestRow, sArchetypeId);
			if (zombie == null)
			{
				Log("召唤失败：SpawnZombie 返回 null（archetypeId=" + sArchetypeId + "，row=" + DemoTestRow + "）");
				return;
			}
			Log("已召唤戴甲僵尸：archetypeId=" + sArchetypeId + " row=" + DemoTestRow + "。预期上方先出现两件防具的 Behaviour.OnEquip，再出现两条 ArmorEquipped 事件；随后可用「45 伤害测试」观察吸收/降档/破甲。");
		}

		/// <summary>直接调用 ModArmorApi.EquipToSlot：给场上每只存活僵尸的空槽补装示例防具（已有防具的槽跳过）。</summary>
		private static void EquipDemoArmorToFieldZombies()
		{
			if (!EnsureInLevel("给场上僵尸补装防具")) return;
			ModZombieView[] views = ModSceneApi.GetZombies(sCurrentBoard);
			int equipped = 0;
			int already = 0;
			int failed = 0;
			for (int i = 0; i < views.Length; i++)
			{
				ModZombieView view = views[i];
				if (!view.IsAlive) continue;
				object zombie = view.Zombie;
				if (zombie == null) continue;
				for (int slotIndex = 0; slotIndex < 2; slotIndex++)
				{
					ModArmorSlot slot = slotIndex == 0 ? ModArmorSlot.Head : ModArmorSlot.Hand;
					string armorId = slotIndex == 0 ? sHeadArmorId : sHandArmorId;
					if (ModArmorApi.HasArmor(zombie, slot))
					{
						already++;
						continue;
					}
					bool ok = ModArmorApi.EquipToSlot(zombie, slot, armorId);
					if (ok) equipped++;
					else failed++;
				}
			}
			WriteLog("补装防具完成：成功 " + equipped + " 件，已有防具跳过 " + already + " 件，失败 " + failed + " 件（场上未死亡僵尸 " + views.Length + " 只）。已有防具不会被覆盖，重复点只会跳过。");
		}

		/// <summary>通过 ModZombieView.Damage 造成 45 点 Generic 伤害；伤害走 Zombie.TakeDamage → ModArmorApi 分池，所以能观察吸收/降档/破甲。</summary>
		private static void DamageDemoZombies()
		{
			if (!EnsureInLevel("45 伤害测试")) return;
			ModZombieView[] views = ModSceneApi.GetZombies(sCurrentBoard);
			int hit = 0;
			for (int i = 0; i < views.Length; i++)
			{
				ModZombieView view = views[i];
				if (!view.IsAlive) continue;
				object zombie = view.Zombie;
				if (!HasDemoArmor(zombie)) continue;
				int bodyBefore = view.Health;
				int requested = view.Damage(DemoTestDamage);
				int bodyAfter = view.Health;
				hit++;
				WriteLog("测试伤害 row=" + view.Row + "：请求 " + DemoTestDamage + "，Damage 返回 " + requested + "（经事件修改后的请求值），本体 HP " + bodyBefore + " -> " + bodyAfter + "；当前头甲=" + DescribeArmorSlot(zombie, ModArmorSlot.Head) + "；手甲=" + DescribeArmorSlot(zombie, ModArmorSlot.Hand));
			}
			if (hit == 0)
			{
				Log("测试伤害跳过：场上没有装备示例防具的存活僵尸。请先点菜单「召唤戴甲僵尸(自动挂装)」或「给场上僵尸补装防具」。");
			}
		}

		/// <summary>只读查询：ModArmorApi.GetArmor 快照（ArmorId/Name/HP/最大HP/档位）。</summary>
		private static void ShowDemoArmorStatus()
		{
			if (!EnsureInLevel("查看场上防具 HP/档位")) return;
			ModZombieView[] views = ModSceneApi.GetZombies(sCurrentBoard);
			int shown = 0;
			for (int i = 0; i < views.Length; i++)
			{
				ModZombieView view = views[i];
				if (!view.IsAlive) continue;
				if (!HasDemoArmor(view.Zombie)) continue;
				shown++;
				WriteLog("防具状态 row=" + view.Row + "：本体 HP=" + view.Health + "/" + view.MaxHealth + "（archetypeId=" + view.ArchetypeId + "）；Head=" + DescribeArmorSlot(view.Zombie, ModArmorSlot.Head) + "；Hand=" + DescribeArmorSlot(view.Zombie, ModArmorSlot.Hand));
			}
			if (shown == 0)
			{
				Log("防具状态：场上暂无装备示例防具的存活僵尸。");
			}
		}

		/// <summary>ModArmorApi.RemoveArmor(..., Scripted)：主动卸下剩余示例防具，观察 OnBreak / ArmorBroken 的 Scripted 原因。</summary>
		private static void RemoveDemoArmorFromFieldZombies()
		{
			if (!EnsureInLevel("卸下示例防具(Scripted)")) return;
			ModZombieView[] views = ModSceneApi.GetZombies(sCurrentBoard);
			int removed = 0;
			for (int i = 0; i < views.Length; i++)
			{
				ModZombieView view = views[i];
				if (!view.IsAlive) continue;
				object zombie = view.Zombie;
				for (int slotIndex = 0; slotIndex < 2; slotIndex++)
				{
					ModArmorSlot slot = slotIndex == 0 ? ModArmorSlot.Head : ModArmorSlot.Hand;
					ModArmorInfo info = ModArmorApi.GetArmor(zombie, slot);
					if (info == null || !IsDemoArmorId(info.ArmorId)) continue;
					if (ModArmorApi.RemoveArmor(zombie, slot, ModArmorRemoveReason.Scripted)) removed++;
				}
			}
			WriteLog("卸下示例防具完成：共移除 " + removed + " 件（原因 Scripted；预期每件出现 Behaviour.OnBreak → ArmorBroken(Scripted)，且不扣僵尸本体 HP）。");
		}

		// ================= 小工具 =================

		private static bool IsDemoArmorId(string theArmorId)
		{
			if (string.IsNullOrEmpty(theArmorId)) return false;
			if (string.Equals(theArmorId, sHeadArmorId, StringComparison.OrdinalIgnoreCase)) return true;
			if (string.Equals(theArmorId, sHandArmorId, StringComparison.OrdinalIgnoreCase)) return true;
			return theArmorId.StartsWith("armor_demo:", StringComparison.OrdinalIgnoreCase);
		}

		private static bool HasDemoArmor(object theZombie)
		{
			if (theZombie == null) return false;
			for (int slotIndex = 0; slotIndex < 2; slotIndex++)
			{
				ModArmorSlot slot = slotIndex == 0 ? ModArmorSlot.Head : ModArmorSlot.Hand;
				ModArmorInfo info = ModArmorApi.GetArmor(theZombie, slot);
				if (info != null && IsDemoArmorId(info.ArmorId)) return true;
			}
			return false;
		}

		private static string DescribeArmorSlot(object theZombie, ModArmorSlot theSlot)
		{
			ModArmorInfo info = ModArmorApi.GetArmor(theZombie, theSlot);
			if (info == null) return "无";
			return info.Name + "[" + info.ArmorId + "] HP=" + info.Health + "/" + info.MaxHealth + " 档位=" + info.StateIndex;
		}

		private static string DescribeZombie(object theZombie)
		{
			if (theZombie == null) return "null";
			return theZombie.GetType().Name + "(row=" + FindRow(theZombie) + ")";
		}

		private static int FindRow(object theZombie)
		{
			if (theZombie == null || sCurrentBoard == null) return -1;
			try
			{
				ModZombieView[] views = ModSceneApi.GetZombies(sCurrentBoard, true);
				for (int i = 0; i < views.Length; i++)
				{
					if (ReferenceEquals(views[i].Zombie, theZombie)) return views[i].Row;
				}
			}
			catch { }
			return -1;
		}

		/// <summary>供 DemoArmorBehaviour 格式化 ModArmorContext 快照（只读字段，不含引擎内部类型）。</summary>
		internal static string DescribeContext(ModArmorContext theCtx)
		{
			if (theCtx == null) return "ctx=null";
			return "armor=" + theCtx.ArmorId + " slot=" + theCtx.Slot + " zombie=" + DescribeZombie(theCtx.Zombie) + " HP=" + theCtx.Health + "/" + theCtx.MaxHealth + " 档位=" + theCtx.StateIndex;
		}

		/// <summary>写示例日志（追加到 Mods/&lt;id&gt;/armor_demo_log.txt）并同步到控制台；日志失败不影响游戏逻辑。</summary>
		internal static void WriteLog(string theLine)
		{
			string line = "[armor_demo] " + (theLine ?? string.Empty);
			try
			{
				if (!string.IsNullOrEmpty(sLogPath))
				{
					string dir = Path.GetDirectoryName(sLogPath);
					if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
					File.AppendAllText(sLogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + line + "\r\n");
				}
			}
			catch { }
			try { Console.WriteLine(line); } catch { }
		}

		// 菜单摘要用短日志（与 WriteLog 同去处）。
		private static void Log(string theLine)
		{
			WriteLog(theLine);
		}
	}
}
