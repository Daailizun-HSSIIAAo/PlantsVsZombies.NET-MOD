using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Text;
using Lawn;

namespace Lawn.Modding
{
	/// <summary>
	/// MOD 防具 API 主机侧自检（全 headless）。覆盖：注册/注销、双槽装配与同槽替换、改血升降档与耗尽、
	/// 伤害分池（Hand 先吸收 / bit0 跳 Hand / bit4 抑制破粒子音效 / 剩余过账）、Killed 清池与 Reset 池复用、
	/// 事件订阅者异常隔离、孤儿实例与重新注册后的回调恢复、存档 v3 往返与 v2 旧段兼容、
	/// 同 Id active 热替换重绑、SetArmorHealth(0) 归零回调重入治疗。
	/// 必须在示例 MOD 加载前运行（示例 MOD 会注册 ZombieTakingDamage 改写伤害/标志）。
	/// </summary>
	internal static class ModArmorSelfTest
	{
		private const string OwnerId = "armor_selftest";
		private const string Ns = OwnerId + ":";

		private sealed class Recorder : ModArmorBehaviour
		{
			private readonly string mTag;
			internal readonly List<string> Calls = new List<string>();

			internal Recorder(string theTag) { mTag = theTag; }

			public override void OnEquip(ModArmorContext theCtx)
			{
				Calls.Add("equip:" + mTag + ":" + theCtx.ArmorId + ":" + theCtx.Health + "/" + theCtx.MaxHealth);
			}

			public override void OnStateChange(ModArmorContext theCtx, int theOldState, int theNewState)
			{
				Calls.Add("state:" + mTag + ":" + theOldState + ">" + theNewState + ":" + theCtx.Health + "/" + theCtx.MaxHealth);
			}

			public override void OnBreak(ModArmorContext theCtx, ModArmorRemoveReason theReason)
			{
				Calls.Add("break:" + mTag + ":" + theReason + ":" + theCtx.Health + "/" + theCtx.MaxHealth);
			}

			public override void OnSteal(ModArmorContext theCtx)
			{
				Calls.Add("steal:" + mTag + ":" + theCtx.ArmorId);
			}

			internal int Count(string thePrefix)
			{
				int n = 0;
				for (int i = 0; i < Calls.Count; i++)
				{
					if (Calls[i].StartsWith(thePrefix, StringComparison.Ordinal)) n++;
				}
				return n;
			}
		}

		private sealed class Probe
		{
			internal readonly List<ModArmorEventArgs> Equipped = new List<ModArmorEventArgs>();
			internal readonly List<ModArmorDamageEventArgs> Absorbed = new List<ModArmorDamageEventArgs>();
			internal readonly List<ModArmorStateEventArgs> State = new List<ModArmorStateEventArgs>();
			internal readonly List<ModArmorBrokenEventArgs> Broken = new List<ModArmorBrokenEventArgs>();
			internal readonly List<string> Trace = new List<string>();
			private readonly Action<ModArmorEventArgs> mOnEquipped;
			private readonly Action<ModArmorDamageEventArgs> mOnAbsorbed;
			private readonly Action<ModArmorStateEventArgs> mOnState;
			private readonly Action<ModArmorBrokenEventArgs> mOnBroken;

			internal Probe()
			{
				mOnEquipped = delegate(ModArmorEventArgs e)
				{
					Equipped.Add(e);
					Trace.Add("equipped:" + e.Slot + ":" + e.ArmorId);
				};
				mOnAbsorbed = delegate(ModArmorDamageEventArgs e)
				{
					Absorbed.Add(e);
					Trace.Add("absorbed:" + e.Slot + ":" + e.Absorbed + ":" + e.Overflow);
				};
				mOnState = delegate(ModArmorStateEventArgs e)
				{
					State.Add(e);
					Trace.Add("state:" + e.Slot + ":" + e.OldState + ">" + e.NewState);
				};
				mOnBroken = delegate(ModArmorBrokenEventArgs e)
				{
					Broken.Add(e);
					Trace.Add("broken:" + e.Slot + ":" + e.Reason + ":" + e.ArmorId);
				};
			}

			internal void Attach()
			{
				ModArmorEvents.ArmorEquipped += mOnEquipped;
				ModArmorEvents.ArmorAbsorbed += mOnAbsorbed;
				ModArmorEvents.ArmorStateChanged += mOnState;
				ModArmorEvents.ArmorBroken += mOnBroken;
			}

			internal void Detach()
			{
				ModArmorEvents.ArmorEquipped -= mOnEquipped;
				ModArmorEvents.ArmorAbsorbed -= mOnAbsorbed;
				ModArmorEvents.ArmorStateChanged -= mOnState;
				ModArmorEvents.ArmorBroken -= mOnBroken;
			}

			internal void Clear()
			{
				Equipped.Clear();
				Absorbed.Clear();
				State.Clear();
				Broken.Clear();
				Trace.Clear();
			}
		}

		private static List<ModArmorState> States(params float[] theThresholds)
		{
			List<ModArmorState> list = new List<ModArmorState>();
			for (int i = 0; i < theThresholds.Length; i++)
			{
				list.Add(new ModArmorState { ThresholdFraction = theThresholds[i] });
			}
			return list;
		}

		private static ModArmorDefinition Reg(List<string> theIds, string theLocalId, ModArmorSlot theSlot, int theHealth, ModArmorBehaviour theBehaviour, List<ModArmorState> theStates, string theParticleId, string theSoundId, bool theWithVisual, string theName)
		{
			ModArmorDefinition def = new ModArmorDefinition();
			def.Id = theLocalId;
			def.Name = theName ?? theLocalId;
			def.Slot = theSlot;
			def.Health = theHealth;
			def.Behaviour = theBehaviour;
			def.States = theStates;
			def.BreakParticleId = theParticleId;
			def.BreakSoundId = theSoundId;
			if (theWithVisual) def.Visual = new ModArmorVisual { TrackName = "anim_head1" };
			if (theIds != null) theIds.Add(theLocalId);
			return ModArmorRegistry.RegisterArmor(def);
		}

		private static ModArmorDefinition Reg(List<string> theIds, string theLocalId, ModArmorSlot theSlot, int theHealth, ModArmorBehaviour theBehaviour, List<ModArmorState> theStates)
		{
			return Reg(theIds, theLocalId, theSlot, theHealth, theBehaviour, theStates, null, null, false, null);
		}

		private static ModArmorDefinition Reg(List<string> theIds, string theLocalId, ModArmorSlot theSlot, int theHealth)
		{
			return Reg(theIds, theLocalId, theSlot, theHealth, null, null, null, null, false, null);
		}

		private static Zombie NewZombie()
		{
			Zombie z = (Zombie)FormatterServices.GetUninitializedObject(typeof(Zombie));
			z.mDead = false;
			z.mBodyHealth = 1000;
			z.mBodyMaxHealth = 1000;
			z.mZombieType = ZombieType.ZOMBIE_NORMAL;
			z.mZombiePhase = ZombiePhase.PHASE_ZOMBIE_NORMAL;
			z.mHasHead = false;
			z.mHasArm = false;
			z.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			return z;
		}

		private static Board NewBoard()
		{
			Board board = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
			board.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			board.mPlants = new List<Plant>();
			board.mZombies = new List<Zombie>();
			board.mProjectiles = new List<Projectile>();
			board.mCoins = new List<Coin>();
			board.mLawnMowers = new List<LawnMower>();
			board.mGridItems = new List<GridItem>();
			return board;
		}

		private static string ReadLog()
		{
			try
			{
				string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ModLoader.LogFileName);
				if (!File.Exists(path)) return string.Empty;
				using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
				using (StreamReader reader = new StreamReader(fs, Encoding.UTF8))
				{
					return reader.ReadToEnd();
				}
			}
			catch { return string.Empty; }
		}

		private static bool LogHas(string theToken)
		{
			return theToken.Length > 0 && ReadLog().IndexOf(theToken, StringComparison.Ordinal) >= 0;
		}

		private static void UnregisterAll(List<string> theIds)
		{
			for (int i = theIds.Count - 1; i >= 0; i--)
			{
				try { ModArmorRegistry.UnregisterArmor(theIds[i]); }
				catch { }
			}
			theIds.Clear();
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			string failDetail = null;
			Action<bool, string> expect = delegate(bool ok, string name)
			{
				if (ok) passed++;
				else
				{
					failed++;
					failDetail = (failDetail == null ? string.Empty : failDetail + ", ") + name;
				}
			};

			List<string> ids = new List<string>();
			Probe probe = new Probe();
			probe.Attach();
			string resetNote = string.Empty;
			try
			{
				using (ModContext.Activate(new ModOwner(OwnerId, "ArmorSelfTest", typeof(ModArmorSelfTest).Assembly)))
				{
					// ============================================================
					// A) 注册/注销基础、Equip 默认值、查询、同槽替换、RemoveArmor
					// ============================================================
					ModArmorDefinition defHelmA = Reg(ids, "helm_a", ModArmorSlot.Head, 100, null, States(1f, 0.6f, 0.3f), "st_replace_particle_xyz", "st_replace_sound_xyz", false, "Helm A");
					ModArmorDefinition defShieldA = Reg(ids, "shield_a", ModArmorSlot.Hand, 60);
					ModArmorDefinition defHelmB = Reg(ids, "helm_b", ModArmorSlot.Head, 80);
					expect(defHelmA != null && defHelmA.IsActive && defHelmA.NamespacedId == Ns + "helm_a" && defHelmA.OwnerId == OwnerId && defShieldA != null && defShieldA.NamespacedId == Ns + "shield_a" && defHelmB != null, "A01 register defs: namespaced id / owner / active");
					expect(ReferenceEquals(ModArmorRegistry.GetArmorById("armor_selftest:HELM_A"), defHelmA) && ReferenceEquals(ModArmorRegistry.GetArmorById("helm_a"), defHelmA), "A02 lookup by namespaced (case-insensitive) and local id");
					bool badHealth = false, badStates = false, badVisual = false;
					try { ModArmorRegistry.RegisterArmor(new ModArmorDefinition { Id = "bad_h", Slot = ModArmorSlot.Head, Health = 0 }); } catch (ArgumentException) { badHealth = true; }
					try { ModArmorRegistry.RegisterArmor(new ModArmorDefinition { Id = "bad_s", Slot = ModArmorSlot.Head, Health = 10, States = States(1f, 0.5f, 0.6f) }); } catch (ArgumentException) { badStates = true; }
					try { ModArmorRegistry.RegisterArmor(new ModArmorDefinition { Id = "bad_v", Slot = ModArmorSlot.Head, Health = 10, Visual = new ModArmorVisual { TrackName = "", TrackPrefix = "" } }); } catch (ArgumentException) { badVisual = true; }
					expect(badHealth && badStates && badVisual, "A03 register validation: Health<=0 / non-descending states / empty visual rejected");

					Zombie zA = NewZombie();
					probe.Clear();
					expect(!ModArmorApi.HasArmor(zA, ModArmorSlot.Head) && ModArmorApi.GetArmorHealth(zA, ModArmorSlot.Head) == -1 && ModArmorApi.GetArmorStateIndex(zA, ModArmorSlot.Head) == -1 && ModArmorApi.GetArmor(zA, ModArmorSlot.Head) == null, "A04 empty zombie queries: no armor / health -1 / state -1 / null info");
					expect(!ModArmorApi.Equip(zA, "no_such_armor") && !ModArmorApi.EquipToSlot(zA, ModArmorSlot.Hand, "helm_a") && !ModArmorApi.EquipToSlot(zA, ModArmorSlot.Head, "shield_a") && !ModArmorApi.Equip(null, "helm_a") && !ModArmorApi.Equip("not-a-zombie", "helm_a"), "A05 equip rejects unknown id / slot mismatch / null / non-zombie");
					expect(probe.Equipped.Count == 0 && probe.Broken.Count == 0 && probe.State.Count == 0, "A06 failed equips raise no events");
					expect(ModArmorApi.EquipToSlot(zA, ModArmorSlot.Head, "helm_a"), "A07 EquipToSlot Head helm_a");
					expect(probe.Equipped.Count == 1 && probe.Equipped[0].ArmorId == Ns + "helm_a" && probe.Equipped[0].Slot == ModArmorSlot.Head && probe.Equipped[0].HealthBefore == 100 && probe.Equipped[0].HealthAfter == 100 && ReferenceEquals(probe.Equipped[0].Zombie, zA), "A08 ArmorEquipped args: namespaced id / slot / 100->100 / zombie");
					expect(probe.State.Count == 0 && probe.Broken.Count == 0 && probe.Absorbed.Count == 0, "A09 equip emits no StateChanged/Broken/Absorbed");
					expect(probe.Trace.Count == 1 && probe.Trace[0] == "equipped:Head:" + Ns + "helm_a", "A10 equip event trace single equipped");
					ModArmorInfo infoA = ModArmorApi.GetArmor(zA, ModArmorSlot.Head);
					expect(infoA != null && infoA.ArmorId == Ns + "helm_a" && infoA.Name == "Helm A" && infoA.Slot == ModArmorSlot.Head && infoA.Health == 100 && infoA.MaxHealth == 100 && infoA.StateIndex == 0 && !infoA.Stealable, "A11 GetArmor snapshot: id/name/slot/health=max/state0/stealable false");
					expect(ModArmorApi.GetArmorHealth(zA, ModArmorSlot.Head) == 100 && ModArmorApi.GetArmorStateIndex(zA, ModArmorSlot.Head) == 0 && ModArmorApi.HasArmor(zA, ModArmorSlot.Head), "A12 health/state/has queries reflect equipped armor");
					expect(!ModArmorApi.HasArmor(zA, ModArmorSlot.Hand) && ModArmorApi.GetArmorHealth(zA, ModArmorSlot.Hand) == -1 && ModArmorApi.GetArmor(zA, ModArmorSlot.Hand) == null, "A13 other slot remains empty");
					expect(ModArmorApi.EquipToSlot(zA, ModArmorSlot.Hand, "shield_a"), "A14 EquipToSlot Hand shield_a");
					expect(ModArmorApi.GetArmorHealth(zA, ModArmorSlot.Head) == 100 && ModArmorApi.GetArmorHealth(zA, ModArmorSlot.Hand) == 60 && ModArmorApi.GetArmor(zA, ModArmorSlot.Hand).ArmorId == Ns + "shield_a" && probe.Equipped.Count == 2 && probe.State.Count == 0 && probe.Broken.Count == 0, "A15 two slots independent: Head 100 / Hand 60");

					// 同槽替换：旧件 Broken(Replaced)，无粒子/音效，无 StateChanged；新件满血生效
					probe.Clear();
					string logBeforeReplace = ReadLog();
					expect(ModArmorApi.Equip(zA, "helm_b"), "A16 Equip(helm_b) same Head slot replaces helm_a");
					ModArmorBrokenEventArgs replacedBroken = probe.Broken.Count == 1 ? probe.Broken[0] : null;
					expect(probe.Broken.Count == 1 && replacedBroken.Slot == ModArmorSlot.Head && replacedBroken.Reason == ModArmorRemoveReason.Replaced && replacedBroken.ArmorId == Ns + "helm_a" && replacedBroken.HealthBefore == 100 && replacedBroken.HealthAfter == 100 && ReferenceEquals(replacedBroken.Zombie, zA), "A17 replaced old armor: ArmorBroken(Replaced) args with old health 100");
					expect(probe.Equipped.Count == 1 && probe.Equipped[0].ArmorId == Ns + "helm_b" && probe.Equipped[0].Slot == ModArmorSlot.Head && probe.Equipped[0].HealthBefore == 80 && probe.Equipped[0].HealthAfter == 80 && probe.Absorbed.Count == 0 && probe.State.Count == 0, "A18 new armor ArmorEquipped once 80->80, no StateChanged/Absorbed");
					expect(probe.Trace.Count == 2 && probe.Trace[0].StartsWith("broken:Head:Replaced:", StringComparison.Ordinal) && probe.Trace[1] == "equipped:Head:" + Ns + "helm_b", "A19 event order on replace: Broken(old) before Equipped(new)");
					expect(ModArmorApi.GetArmorHealth(zA, ModArmorSlot.Head) == 80 && ModArmorApi.GetArmor(zA, ModArmorSlot.Head).ArmorId == Ns + "helm_b" && ModArmorApi.GetArmor(zA, ModArmorSlot.Head).StateIndex == 0 && ModArmorApi.GetArmorHealth(zA, ModArmorSlot.Hand) == 60, "A20 replaced slot holds helm_b full 80, Hand shield untouched 60");
					expect(logBeforeReplace.IndexOf("st_replace_particle_xyz", StringComparison.Ordinal) < 0 && logBeforeReplace.IndexOf("st_replace_sound_xyz", StringComparison.Ordinal) < 0, "A21 Replaced emits no break particle/sound (no effect tokens in mods_log)");

					// RemoveArmor(Scripted)
					probe.Clear();
					expect(ModArmorApi.RemoveArmor(zA, ModArmorSlot.Hand, ModArmorRemoveReason.Scripted), "A22 RemoveArmor Hand Scripted");
					expect(probe.Broken.Count == 1 && probe.Broken[0].Slot == ModArmorSlot.Hand && probe.Broken[0].Reason == ModArmorRemoveReason.Scripted && probe.Broken[0].ArmorId == Ns + "shield_a" && probe.Broken[0].HealthBefore == 60 && probe.Broken[0].HealthAfter == 60 && probe.Equipped.Count == 0 && probe.State.Count == 0, "A23 ArmorBroken(Scripted) args for removed Hand armor");
					expect(!ModArmorApi.HasArmor(zA, ModArmorSlot.Hand) && ModArmorApi.GetArmorHealth(zA, ModArmorSlot.Hand) == -1 && ModArmorApi.GetArmor(zA, ModArmorSlot.Hand) == null && ModArmorApi.HasArmor(zA, ModArmorSlot.Head) && ModArmorApi.GetArmorHealth(zA, ModArmorSlot.Head) == 80, "A24 removed Hand empty, Head preserved 80");
					expect(!ModArmorApi.RemoveArmor(zA, ModArmorSlot.Hand, ModArmorRemoveReason.Scripted) && probe.Broken.Count == 1 && !ModArmorApi.SetArmorHealth(zA, ModArmorSlot.Hand, 10) && ModArmorApi.HasArmor(zA, ModArmorSlot.Head), "A25 remove/set on empty slot returns false, no extra events");

					// 死亡/非法目标
					Zombie zDead = NewZombie();
					zDead.mDead = true;
					expect(!ModArmorApi.Equip(zDead, "helm_b") && !ModArmorApi.EquipToSlot(zDead, ModArmorSlot.Hand, "shield_a") && !ModArmorApi.HasArmor(zDead, ModArmorSlot.Head) && ModArmorApi.GetArmorHealth(zDead, ModArmorSlot.Head) == -1 && !ModArmorApi.SetArmorHealth(zDead, ModArmorSlot.Head, 10) && !ModArmorApi.RemoveArmor(zDead, ModArmorSlot.Head, ModArmorRemoveReason.Scripted), "A26 dead zombie rejected by equip/has/health/set/remove");
					expect(!ModArmorApi.RemoveArmor(zA, ModArmorSlot.Head, (ModArmorRemoveReason)99), "A27 RemoveArmor rejects invalid reason enum");

					// ============================================================
					// B) SetArmorHealth：边界/升降档/StateChanged/耗尽清槽
					// ============================================================
					Recorder recTh = new Recorder("th");
					Reg(ids, "helm_th", ModArmorSlot.Head, 100, recTh, States(1f, 0.75f, 0.25f));
					Zombie zB = NewZombie();
					probe.Clear();
					expect(ModArmorApi.Equip(zB, "helm_th") && ModArmorApi.GetArmorHealth(zB, ModArmorSlot.Head) == 100 && ModArmorApi.GetArmorStateIndex(zB, ModArmorSlot.Head) == 0 && recTh.Count("equip:th:") == 1 && recTh.Count("state:") == 0, "B01 equip threshold armor: health 100 / state 0 / OnEquip once");
					expect(ModArmorApi.SetArmorHealth(zB, ModArmorSlot.Head, 75) && ModArmorApi.GetArmorHealth(zB, ModArmorSlot.Head) == 75 && ModArmorApi.GetArmorStateIndex(zB, ModArmorSlot.Head) == 0 && probe.State.Count == 0 && recTh.Count("state:") == 0, "B02 SetArmorHealth 75 == threshold: stays state 0, no StateChanged");
					expect(ModArmorApi.SetArmorHealth(zB, ModArmorSlot.Head, 74) && ModArmorApi.GetArmorHealth(zB, ModArmorSlot.Head) == 74 && ModArmorApi.GetArmorStateIndex(zB, ModArmorSlot.Head) == 1 && probe.State.Count == 1, "B03 SetArmorHealth 74 crosses state 0->1 (StateChanged once)");
					ModArmorStateEventArgs st1 = probe.State.Count > 0 ? probe.State[0] : null;
					expect(st1 != null && st1.OldState == 0 && st1.NewState == 1 && st1.Slot == ModArmorSlot.Head && st1.ArmorId == Ns + "helm_th" && st1.HealthBefore == 74 && st1.HealthAfter == 74 && ReferenceEquals(st1.Zombie, zB), "B04 StateChanged args: Head 0->1, health 74/74");
					expect(recTh.Count("state:") == 1 && recTh.Count("state:th:0>1:74/100") == 1, "B05 OnStateChange called once with old/new state and ctx health 74/100");
					expect(ModArmorApi.SetArmorHealth(zB, ModArmorSlot.Head, 75) && ModArmorApi.GetArmorHealth(zB, ModArmorSlot.Head) == 75 && ModArmorApi.GetArmorStateIndex(zB, ModArmorSlot.Head) == 0 && probe.State.Count == 2 && probe.State[1].OldState == 1 && probe.State[1].NewState == 0 && probe.State[1].HealthAfter == 75 && recTh.Count("state:th:1>0:75/100") == 1, "B06 raising armor 74->75 crosses 1->0, StateChanged + OnStateChange once");
					expect(ModArmorApi.SetArmorHealth(zB, ModArmorSlot.Head, 100) && ModArmorApi.GetArmorStateIndex(zB, ModArmorSlot.Head) == 0 && probe.State.Count == 2 && recTh.Count("state:") == 2, "B07 raising within state 0 emits no extra StateChanged");
					expect(ModArmorApi.SetArmorHealth(zB, ModArmorSlot.Head, 25) && ModArmorApi.GetArmorStateIndex(zB, ModArmorSlot.Head) == 1 && probe.State.Count == 3 && probe.State[2].OldState == 0 && probe.State[2].NewState == 1 && recTh.Count("state:th:0>1:25/100") == 1, "B08 SetArmorHealth 25 == threshold: crosses 0->1 only once (25<75, 25<25 false)");
					expect(ModArmorApi.SetArmorHealth(zB, ModArmorSlot.Head, 24) && ModArmorApi.GetArmorStateIndex(zB, ModArmorSlot.Head) == 2 && probe.State.Count == 4 && probe.State[3].OldState == 1 && probe.State[3].NewState == 2 && recTh.Count("state:th:1>2:24/100") == 1, "B09 SetArmorHealth 24 crosses 1->2 (StateChanged once)");
					expect(ModArmorApi.SetArmorHealth(zB, ModArmorSlot.Head, 10) && ModArmorApi.GetArmorStateIndex(zB, ModArmorSlot.Head) == 2 && probe.State.Count == 4 && probe.Broken.Count == 0 && recTh.Count("state:") == 4, "B10 lowering within state 2 no event, no break");
					expect(ModArmorApi.SetArmorHealth(zB, ModArmorSlot.Head, 10) && probe.State.Count == 4 && recTh.Count("state:") == 4 && probe.Broken.Count == 0, "B10b setting same health is a true no-op (no events)");
					probe.Clear();
					expect(ModArmorApi.SetArmorHealth(zB, ModArmorSlot.Head, 0), "B11 SetArmorHealth(0) returns true");
					expect(probe.State.Count == 0 && recTh.Count("state:") == 4, "B12 lethal SetArmorHealth from max state emits no extra StateChanged");
					expect(probe.Broken.Count == 1 && probe.Broken[0].Reason == ModArmorRemoveReason.Depleted && probe.Broken[0].Slot == ModArmorSlot.Head && probe.Broken[0].ArmorId == Ns + "helm_th" && probe.Broken[0].HealthBefore == 0 && probe.Broken[0].HealthAfter == 0, "B13 Broken(Depleted) once with health 0 on SetArmorHealth(0)");
					expect(recTh.Count("break:th:Depleted:0/100") == 1, "B14 OnBreak(Depleted) once with ctx health 0/100");
					expect(probe.Trace.Count == 1 && probe.Trace[0] == "broken:Head:Depleted:" + Ns + "helm_th", "B15 only Broken event on lethal SetArmorHealth from state 2");
					expect(!ModArmorApi.HasArmor(zB, ModArmorSlot.Head) && ModArmorApi.GetArmorHealth(zB, ModArmorSlot.Head) == -1 && ModArmorApi.GetArmor(zB, ModArmorSlot.Head) == null && ModArmorApi.GetArmorStateIndex(zB, ModArmorSlot.Head) == -1, "B16 slot cleared after depletion");
					expect(!ModArmorApi.SetArmorHealth(zB, ModArmorSlot.Head, 50) && !ModArmorApi.RemoveArmor(zB, ModArmorSlot.Head, ModArmorRemoveReason.Depleted) && probe.Broken.Count == 1, "B17 set/remove on depleted empty slot returns false, no events");

					Zombie zB2 = NewZombie();
					probe.Clear();
					recTh.Calls.Clear();
					expect(ModArmorApi.Equip(zB2, "helm_th") && ModArmorApi.SetArmorHealth(zB2, ModArmorSlot.Head, 999) && ModArmorApi.GetArmorHealth(zB2, ModArmorSlot.Head) == 100 && ModArmorApi.GetArmorStateIndex(zB2, ModArmorSlot.Head) == 0 && probe.State.Count == 0 && probe.Broken.Count == 0 && recTh.Count("state:") == 0, "B18 SetArmorHealth clamps above max (999->100), no events");
					probe.Clear();
					expect(ModArmorApi.SetArmorHealth(zB2, ModArmorSlot.Head, -7) && probe.State.Count == 1 && probe.State[0].OldState == 0 && probe.State[0].NewState == 2 && probe.State[0].HealthBefore == 0 && probe.State[0].HealthAfter == 0 && probe.Broken.Count == 1 && probe.Broken[0].Reason == ModArmorRemoveReason.Depleted && probe.Broken[0].HealthBefore == 0 && probe.Broken[0].HealthAfter == 0, "B19 negative health clamps to 0: StateChanged 0->2 then Broken(Depleted)");
					expect(probe.Trace.Count == 2 && probe.Trace[0] == "state:Head:0>2" && probe.Trace[1] == "broken:Head:Depleted:" + Ns + "helm_th" && recTh.Count("state:th:0>2:0/100") == 1 && recTh.Count("break:th:Depleted:0/100") == 1 && !ModArmorApi.HasArmor(zB2, ModArmorSlot.Head), "B20 fatal SetArmorHealth(0) path: OnStateChange then OnBreak, StateChanged before Broken, slot cleared");

					// ============================================================
					// C) 伤害分池：Hand 先吸收、Head 再吸收、剩余过账 body；bit0 跳 Hand；阈值；内部 ApplySplit
					// ============================================================
					Recorder recShieldC = new Recorder("shieldC");
					Recorder recHelmC = new Recorder("helmC");
					Reg(ids, "shield_c", ModArmorSlot.Hand, 30, recShieldC, null);
					Reg(ids, "helm_c", ModArmorSlot.Head, 100, recHelmC, States(1f, 0.6f, 0.3f));
					Zombie zC = NewZombie();
					probe.Clear();
					expect(ModArmorApi.Equip(zC, "shield_c") && ModArmorApi.Equip(zC, "helm_c"), "C01 equip Hand shield_c(30) + Head helm_c(100, states 1/0.6/0.3)");
					probe.Clear();
					recShieldC.Calls.Clear();
					recHelmC.Calls.Clear();
					int dmgRet = ModZombieDamageApi.Damage(zC, 20);
					expect(dmgRet == 20 && ModArmorApi.GetArmorHealth(zC, ModArmorSlot.Hand) == 10 && ModArmorApi.GetArmorHealth(zC, ModArmorSlot.Head) == 100 && ModArmorApi.GetArmorStateIndex(zC, ModArmorSlot.Head) == 0 && zC.mBodyHealth == 1000, "C02 Damage 20: Hand 30->10 absorbs all, Head 100 untouched, body 1000 untouched");
					expect(probe.Absorbed.Count == 1 && probe.Absorbed[0].Slot == ModArmorSlot.Hand && probe.Absorbed[0].Absorbed == 20 && probe.Absorbed[0].Overflow == 0 && probe.Absorbed[0].HealthBefore == 30 && probe.Absorbed[0].HealthAfter == 10 && ReferenceEquals(probe.Absorbed[0].Zombie, zC), "C03 ArmorAbsorbed args: Hand absorbed 20 overflow 0 before 30 after 10");
					expect(probe.Broken.Count == 0 && probe.State.Count == 0 && recShieldC.Count("state:") == 0 && recHelmC.Count("state:") == 0 && recHelmC.Count("equip:") == 0, "C04 no break/state/equip during partial absorption");

					probe.Clear();
					int dmgRet2 = ModZombieDamageApi.Damage(zC, 30);
					expect(dmgRet2 == 30 && ModArmorApi.GetArmorHealth(zC, ModArmorSlot.Hand) == -1 && ModArmorApi.GetArmorHealth(zC, ModArmorSlot.Head) == 80 && zC.mBodyHealth == 1000 && probe.Absorbed.Count == 2, "C05 Damage 30: Hand 10 exhausted then Head 100->80 absorbs overflow 20, body 1000");
					string c05Trace = string.Join("|", probe.Trace.ToArray());
					string c05Expected = "absorbed:Hand:10:20|broken:Hand:Depleted:" + Ns + "shield_c|absorbed:Head:20:0";
					expect(c05Trace == c05Expected, "C06 Damage 30 pool/event order: Hand absorbed(10/overflow20) -> Broken(Hand,Depleted) -> Head absorbed(20/overflow0)");
					expect(probe.Broken.Count == 1 && probe.Broken[0].Slot == ModArmorSlot.Hand && probe.Broken[0].Reason == ModArmorRemoveReason.Depleted && probe.Broken[0].ArmorId == Ns + "shield_c" && probe.Broken[0].HealthBefore == 0 && probe.Broken[0].HealthAfter == 0, "C07 Broken(Hand,Depleted) args health 0/0, armor id shield_c");
					expect(recShieldC.Count("break:shieldC:Depleted:0/30") == 1 && recHelmC.Count("state:") == 0 && recHelmC.Count("break:") == 0, "C08 Hand OnBreak(Depleted) ctx 0/30; Head untouched");
					ModArmorDamageEventArgs aHand = probe.Absorbed.Count > 0 ? probe.Absorbed[0] : null;
					ModArmorDamageEventArgs aHead = probe.Absorbed.Count > 1 ? probe.Absorbed[1] : null;
					expect(aHand != null && aHand.Absorbed == 10 && aHand.Overflow == 20 && aHand.HealthBefore == 10 && aHand.HealthAfter == 0 && aHand.DamageFlags == 0u, "C09 Hand ArmorAbsorbed 10/20 before 10 after 0, flags 0");
					expect(aHead != null && aHead.Absorbed == 20 && aHead.Overflow == 0 && aHead.HealthBefore == 100 && aHead.HealthAfter == 80 && aHead.ArmorId == Ns + "helm_c", "C10 Head ArmorAbsorbed 20/0 before 100 after 80");

					probe.Clear();
					recShieldC.Calls.Clear();
					recHelmC.Calls.Clear();
					int dmgRet3 = ModZombieDamageApi.Damage(zC, 60);
					expect(dmgRet3 == 60 && ModArmorApi.GetArmorHealth(zC, ModArmorSlot.Head) == 20 && ModArmorApi.GetArmorStateIndex(zC, ModArmorSlot.Head) == 2 && zC.mBodyHealth == 1000, "C11 Damage 60: Head 80->20 enters state 2 (20<30 threshold of states 1/0.6/0.3), body 1000");
					expect(probe.Absorbed.Count == 1 && probe.Absorbed[0].Slot == ModArmorSlot.Head && probe.Absorbed[0].Absorbed == 60 && probe.Absorbed[0].Overflow == 0 && probe.Absorbed[0].HealthBefore == 80 && probe.Absorbed[0].HealthAfter == 20, "C12 Head ArmorAbsorbed 60/0 before 80 after 20");
					expect(probe.Trace.Count == 2 && probe.Trace[0] == "absorbed:Head:60:0" && probe.Trace[1] == "state:Head:0>2", "C13 Damage path event order: ArmorAbsorbed then ArmorStateChanged (0->2)");
					ModArmorStateEventArgs cState = probe.State.Count > 0 ? probe.State[0] : null;
					expect(cState != null && cState.OldState == 0 && cState.NewState == 2 && cState.Slot == ModArmorSlot.Head && cState.ArmorId == Ns + "helm_c" && cState.HealthBefore == 20 && cState.HealthAfter == 20, "C14 Damage-driven StateChanged args: Head 0->2, health 20/20");
					expect(recHelmC.Count("state:helmC:0>2:20/100") == 1 && recHelmC.Count("state:") == 1 && probe.Broken.Count == 0, "C15 Damage-driven OnStateChange once with old 0 new 2 ctx 20/100, no break");

					// 剩余伤害过账本体：Head 20 被 40 伤害打空，吸收 20，溢出 20 进入 body（1000->980）
					probe.Clear();
					recHelmC.Calls.Clear();
					int dmgRet4 = ModZombieDamageApi.Damage(zC, 40);
					expect(dmgRet4 == 40 && ModArmorApi.GetArmorHealth(zC, ModArmorSlot.Head) == -1 && !ModArmorApi.HasArmor(zC, ModArmorSlot.Head) && zC.mBodyHealth == 980, "C16 Damage 40 vs Head 20: Head exhausted, overflow 20 passes to body (1000->980)");
					ModArmorDamageEventArgs c16Absorb = probe.Absorbed.Count == 1 ? probe.Absorbed[0] : null;
					ModArmorBrokenEventArgs c16Broken = probe.Broken.Count == 1 ? probe.Broken[0] : null;
					expect(c16Absorb != null && c16Absorb.Slot == ModArmorSlot.Head && c16Absorb.Absorbed == 20 && c16Absorb.Overflow == 20 && c16Absorb.HealthBefore == 20 && c16Absorb.HealthAfter == 0, "C17 Head ArmorAbsorbed 20/20 before 20 after 0");
					expect(c16Broken != null && c16Broken.Slot == ModArmorSlot.Head && c16Broken.Reason == ModArmorRemoveReason.Depleted && c16Broken.ArmorId == Ns + "helm_c" && c16Broken.HealthBefore == 0 && c16Broken.HealthAfter == 0 && probe.State.Count == 0, "C18 Broken(Head,Depleted) args health 0/0, no StateChanged on lethal damage");
					expect(probe.Trace.Count == 2 && probe.Trace[0] == "absorbed:Head:20:20" && probe.Trace[1] == "broken:Head:Depleted:" + Ns + "helm_c", "C19 lethal damage trace: ArmorAbsorbed then ArmorBroken only");
					expect(recHelmC.Count("break:helmC:Depleted:0/100") == 1 && recHelmC.Count("state:") == 0, "C20 Head OnBreak(Depleted) once ctx 0/100, no OnStateChange on lethal damage");

					// 直接调用 internal ApplySplit：Hand 先吸收、bit0 跳过 Hand、bit4 抑制粒子/音效
					Recorder recHelmD = new Recorder("helmD");
					Recorder recShieldD = new Recorder("shieldD");
					Reg(ids, "helm_d", ModArmorSlot.Head, 80, recHelmD, null, "st_normal_particle_A1", "st_normal_sound_A1", false, null);
					Reg(ids, "shield_d", ModArmorSlot.Hand, 50, recShieldD, null, null, null, false, null);
					Zombie zD = NewZombie();
					ModArmorApi.EquipToSlot(zD, ModArmorSlot.Head, "helm_d");
					ModArmorApi.EquipToSlot(zD, ModArmorSlot.Hand, "shield_d");
					probe.Clear();
					recHelmD.Calls.Clear();
					recShieldD.Calls.Clear();
					int splitIn = 30;
					uint splitFlags = 0u;
					int splitOut = ModArmorApi.ApplySplit(zD, ref splitIn, splitFlags, ModArmorSlot.Hand);
					expect(splitOut == 0 && splitIn == 0 && ModArmorApi.GetArmorHealth(zD, ModArmorSlot.Hand) == 20 && ModArmorApi.GetArmorHealth(zD, ModArmorSlot.Head) == 80 && zD.mBodyHealth == 1000, "D01 ApplySplit(Hand,30,flags0): Hand 50->20 absorbs all, returns 0, Head/body untouched");
					expect(probe.Absorbed.Count == 1 && probe.Absorbed[0].Slot == ModArmorSlot.Hand && probe.Absorbed[0].Absorbed == 30 && probe.Absorbed[0].Overflow == 0 && probe.Absorbed[0].HealthBefore == 50 && probe.Absorbed[0].HealthAfter == 20 && probe.Absorbed[0].DamageFlags == 0u, "D02 ApplySplit Hand ArmorAbsorbed 30/0 before 50 after 20");
					expect(probe.Broken.Count == 0 && probe.State.Count == 0 && probe.Equipped.Count == 0 && recHelmD.Count("break:") == 0, "D03 ApplySplit non-lethal: no Broken/State/Equipped");

					probe.Clear();
					int splitIn2 = 30;
					uint splitFlags2 = 1u;
					int splitOut2 = ModArmorApi.ApplySplit(zD, ref splitIn2, splitFlags2, ModArmorSlot.Hand);
					expect(splitOut2 == 30 && splitIn2 == 30 && ModArmorApi.GetArmorHealth(zD, ModArmorSlot.Hand) == 20 && ModArmorApi.GetArmorHealth(zD, ModArmorSlot.Head) == 80 && probe.Absorbed.Count == 0 && probe.Broken.Count == 0, "D04 ApplySplit(Hand,30,bit0): Hand skipped, damage unchanged 30, no events, Hand stays 20");

					probe.Clear();
					int splitIn3 = 30;
					uint splitFlags3 = 1u;
					int splitOut3 = ModArmorApi.ApplySplit(zD, ref splitIn3, splitFlags3, ModArmorSlot.Head);
					expect(splitOut3 == 0 && splitIn3 == 0 && ModArmorApi.GetArmorHealth(zD, ModArmorSlot.Head) == 50 && ModArmorApi.GetArmorHealth(zD, ModArmorSlot.Hand) == 20 && probe.Absorbed.Count == 1 && probe.Absorbed[0].Slot == ModArmorSlot.Head && probe.Absorbed[0].Absorbed == 30 && probe.Absorbed[0].DamageFlags == 1u, "D05 ApplySplit(Head,30,bit0): bit0 only bypasses Hand, Head 80->50 still absorbs, returns 0");

					probe.Clear();
					int splitIn4 = 25;
					uint splitFlags4 = 0u;
					int splitOut4 = ModArmorApi.ApplySplit(zD, ref splitIn4, splitFlags4, ModArmorSlot.Hand);
					expect(splitOut4 == 5 && splitIn4 == 5 && ModArmorApi.GetArmorHealth(zD, ModArmorSlot.Hand) == -1 && !ModArmorApi.HasArmor(zD, ModArmorSlot.Hand) && ModArmorApi.GetArmorHealth(zD, ModArmorSlot.Head) == 50 && zD.mBodyHealth == 1000, "D06 ApplySplit(Hand,25): Hand 20 absorbs 20, remaining 5 returned as overflow, Hand broken/cleared, Head untouched");
					expect(probe.Absorbed.Count == 1 && probe.Absorbed[0].Slot == ModArmorSlot.Hand && probe.Absorbed[0].Absorbed == 20 && probe.Absorbed[0].Overflow == 5 && probe.Absorbed[0].HealthBefore == 20 && probe.Absorbed[0].HealthAfter == 0, "D07 ApplySplit overflow ArmorAbsorbed: absorbed 20 / overflow 5 / before 20 / after 0");
					expect(probe.Broken.Count == 1 && probe.Broken[0].Slot == ModArmorSlot.Hand && probe.Broken[0].Reason == ModArmorRemoveReason.Depleted && probe.Broken[0].ArmorId == Ns + "shield_d" && probe.Trace.Count == 2 && probe.Trace[0] == "absorbed:Hand:20:5" && probe.Trace[1] == "broken:Hand:Depleted:" + Ns + "shield_d", "D08 ApplySplit lethal trace: ArmorAbsorbed then Broken(Hand,Depleted)");

					// bit4 仍过账/仍破坏/仍派发事件，但不生成破粒子/音效
					probe.Clear();
					recHelmD.Calls.Clear();
					int splitIn5 = 20;
					uint splitFlags5 = 16u;
					int splitOut5 = ModArmorApi.ApplySplit(zD, ref splitIn5, splitFlags5, ModArmorSlot.Head);
					expect(splitOut5 == 0 && splitIn5 == 0 && ModArmorApi.GetArmorHealth(zD, ModArmorSlot.Head) == 30 && probe.Absorbed.Count == 1 && probe.Absorbed[0].Slot == ModArmorSlot.Head && probe.Absorbed[0].Absorbed == 20 && probe.Absorbed[0].DamageFlags == 16u, "D09 ApplySplit(Head,20,bit4): still absorbs 50->30, event flags 16");
					string dLogAfter = ReadLog();
					expect(dLogAfter.IndexOf("st_normal_particle_A1", StringComparison.Ordinal) < 0 && dLogAfter.IndexOf("st_normal_sound_A1", StringComparison.Ordinal) < 0 && probe.Broken.Count == 0, "D10 bit4 non-lethal: no break effects emitted yet, no Broken");

					probe.Clear();
					recHelmD.Calls.Clear();
					int splitIn6 = 30;
					uint splitFlags6 = 16u;
					int splitOut6 = ModArmorApi.ApplySplit(zD, ref splitIn6, splitFlags6, ModArmorSlot.Head);
					expect(splitOut6 == 0 && splitIn6 == 0 && ModArmorApi.GetArmorHealth(zD, ModArmorSlot.Head) == -1 && !ModArmorApi.HasArmor(zD, ModArmorSlot.Head), "D11 ApplySplit(Head,30,bit4): Head 30->0 broken and cleared");
					expect(probe.Absorbed.Count == 1 && probe.Absorbed[0].Absorbed == 30 && probe.Absorbed[0].Overflow == 0 && probe.Absorbed[0].DamageFlags == 16u && probe.Broken.Count == 1 && probe.Broken[0].Reason == ModArmorRemoveReason.Depleted && probe.Broken[0].Slot == ModArmorSlot.Head && probe.Broken[0].ArmorId == Ns + "helm_d", "D12 bit4 lethal: ArmorAbsorbed(30/0,flags16) + Broken(Head,Depleted) still fire");
					expect(recHelmD.Count("break:helmD:Depleted:0/80") == 1, "D13 bit4 lethal: OnBreak(Depleted) still called with ctx 0/80");
					string dLogBit4 = ReadLog();
					expect(dLogBit4.IndexOf("st_normal_particle_A1", StringComparison.Ordinal) < 0 && dLogBit4.IndexOf("st_normal_sound_A1", StringComparison.Ordinal) < 0, "D14 bit4 suppresses break particle and sound (no effect tokens for helm_d)");

					// 正常破坏（无 bit4）应尝试破粒子 + 音效；headless 无粒子/音效定义 → 失败仅记日志，不崩
					Zombie zE = NewZombie();
					zE.mBodyHealth = 1000;
					Reg(ids, "helm_bolt", ModArmorSlot.Head, 30, null, null, "st_bolt_particle_A3", "st_bolt_sound_A3", false, null);
					probe.Clear();
					expect(ModArmorApi.EquipToSlot(zE, ModArmorSlot.Head, "helm_bolt"), "D15 equip helm_bolt(30) for normal lethal break");
					probe.Clear();
					int boltRet = ModZombieDamageApi.Damage(zE, 50);
					expect(boltRet == 50 && ModArmorApi.GetArmorHealth(zE, ModArmorSlot.Head) == -1 && zE.mBodyHealth == 980 && probe.Broken.Count == 1 && probe.Broken[0].Reason == ModArmorRemoveReason.Depleted && probe.Absorbed.Count == 1 && probe.Absorbed[0].Absorbed == 30 && probe.Absorbed[0].Overflow == 20, "D16 normal break via Damage: Helm 30 absorbs 30, 20 overflows to body (1000->980), Broken(Depleted)");
					string dLogBolt = ReadLog();
					expect(dLogBolt.IndexOf("st_bolt_particle_A3", StringComparison.Ordinal) >= 0, "D17 normal break (no bit4) attempts BreakParticleId: particle-missing diagnostic logged for helm_bolt");
					expect(dLogBolt.IndexOf("st_bolt_sound_A3", StringComparison.Ordinal) >= 0, "D18 normal break (no bit4) attempts BreakSoundId: sound-not-registered diagnostic logged for helm_bolt");
					expect(zE.mBodyHealth == 980 && probe.Broken.Count == 1, "D19 D16/D17/D18 effect attempts do not disturb damage flow or break event");

					// bit4 经统一 Damage 入口：Hand 直接过账 body（跳过 Hand），Head 仍吸收，且破时不生粒子/声
					Reg(ids, "shield_bit4", ModArmorSlot.Hand, 40, null, null, "st_bit4_particle_A2", "st_bit4_sound_A2", false, null);
					Zombie zG = NewZombie();
					expect(ModArmorApi.EquipToSlot(zG, ModArmorSlot.Hand, "shield_bit4"), "D20 equip shield_bit4(40)");
					probe.Clear();
					int bit4Ret = ModZombieDamageApi.Damage(zG, 60, ModZombieDamageKind.Generic, null, 16u);
					expect(bit4Ret == 60 && ModArmorApi.GetArmorHealth(zG, ModArmorSlot.Hand) == -1 && zG.mBodyHealth == 980 && probe.Absorbed.Count == 1 && probe.Absorbed[0].Slot == ModArmorSlot.Hand && probe.Absorbed[0].Absorbed == 40 && probe.Absorbed[0].Overflow == 20 && probe.Absorbed[0].DamageFlags == 16u && probe.Broken.Count == 1 && probe.Broken[0].Slot == ModArmorSlot.Hand && probe.Broken[0].Reason == ModArmorRemoveReason.Depleted, "D21 Damage(60,flags bit4): Hand 40 absorbs 40 and breaks; overflow 20 passes to body (1000->980); Absorbed/Broken events still fire");
					string bit4Log = ReadLog();
					expect(bit4Log.IndexOf("st_bit4_particle_A2", StringComparison.Ordinal) < 0 && bit4Log.IndexOf("st_bit4_sound_A2", StringComparison.Ordinal) < 0, "D22 bit4 with Hand armor: no break effects emitted");

					// bit4 对 Head 仍吸收，正常破坏时无粒子/音效
					Reg(ids, "helm_bit4", ModArmorSlot.Head, 40, null, null, "st_bit4_particle_A2", "st_bit4_sound_A2", false, null);
					expect(ModArmorApi.EquipToSlot(zG, ModArmorSlot.Head, "helm_bit4"), "D23 equip helm_bit4(40) on same zombie");
					probe.Clear();
					int bit4HeadRet = ModZombieDamageApi.Damage(zG, 50, ModZombieDamageKind.Generic, null, 16u);
					expect(bit4HeadRet == 50 && ModArmorApi.GetArmorHealth(zG, ModArmorSlot.Head) == -1 && zG.mBodyHealth == 970 && probe.Absorbed.Count == 1 && probe.Absorbed[0].Slot == ModArmorSlot.Head && probe.Absorbed[0].Absorbed == 40 && probe.Absorbed[0].Overflow == 10 && probe.Absorbed[0].DamageFlags == 16u && probe.Broken.Count == 1 && probe.Broken[0].Slot == ModArmorSlot.Head && probe.Broken[0].Reason == ModArmorRemoveReason.Depleted, "D24 Damage(50,bit4): Hand empty, Head 40 absorbs 40 and breaks; overflow 10 passes to body (980->970); events still fire");
					string bit4HeadLog = ReadLog();
					expect(bit4HeadLog.IndexOf("st_bit4_particle_A2", StringComparison.Ordinal) < 0 && bit4HeadLog.IndexOf("st_bit4_sound_A2", StringComparison.Ordinal) < 0, "D25 bit4 Head break: normal Depleted break produces no particle/sound tokens");

					// 原版头盔位于 Hand 与 Head 两池之间：它只能接收 Hand 结算后的余量，
					// 后续 MOD Head 不受已被原版头盔吸收的伤害影响。
					Reg(ids, "shield_mix", ModArmorSlot.Hand, 20);
					Reg(ids, "helm_mix", ModArmorSlot.Head, 20);
					Zombie zMix = NewZombie();
					zMix.mHelmType = HelmType.HELMTYPE_TRAFFIC_CONE;
					zMix.mHelmHealth = 100;
					zMix.mHelmMaxHealth = 100;
					expect(ModArmorApi.EquipToSlot(zMix, ModArmorSlot.Hand, "shield_mix") && ModArmorApi.EquipToSlot(zMix, ModArmorSlot.Head, "helm_mix"), "D26 equip Hand(20) + MOD Head(20) on zombie with vanilla helm(100)");
					probe.Clear();
					int mixedRet = ModZombieDamageApi.Damage(zMix, 30);
					expect(mixedRet == 30 && !ModArmorApi.HasArmor(zMix, ModArmorSlot.Hand) && zMix.mHelmHealth == 90 && ModArmorApi.GetArmorHealth(zMix, ModArmorSlot.Head) == 20 && zMix.mBodyHealth == 1000, "D27 Damage 30: Hand 20 absorbs 20/breaks, remaining 10 goes to vanilla helm (100->90); MOD Head and body untouched");

					// ============================================================
					// E) 事件隔离 + RemoveHandlersFromAssembly
					// ============================================================
					Zombie zIso = NewZombie();
					int eqCount = 0, brCount = 0;
					Action<ModArmorEventArgs> throwEq = delegate(ModArmorEventArgs e) { throw new InvalidOperationException("selftest-boom-equipped"); };
					Action<ModArmorEventArgs> countEq = delegate(ModArmorEventArgs e) { if (e.Slot == ModArmorSlot.Head && e.ArmorId == Ns + "helm_b") eqCount++; };
					Action<ModArmorBrokenEventArgs> throwBr = delegate(ModArmorBrokenEventArgs e) { throw new InvalidOperationException("selftest-boom-broken"); };
					Action<ModArmorBrokenEventArgs> countBr = delegate(ModArmorBrokenEventArgs e) { if (e.Slot == ModArmorSlot.Head && e.ArmorId == Ns + "helm_b") brCount++; };
					ModArmorEvents.ArmorEquipped += throwEq;
					ModArmorEvents.ArmorEquipped += countEq;
					ModArmorEvents.ArmorBroken += throwBr;
					ModArmorEvents.ArmorBroken += countBr;
					probe.Clear();
					bool eqThrew = false;
					bool eqOk = false;
					try { eqOk = ModArmorApi.EquipToSlot(zIso, ModArmorSlot.Head, "helm_b"); }
					catch (Exception) { eqThrew = true; }
					expect(eqOk && !eqThrew, "E01 Equip succeeds despite throwing ArmorEquipped subscriber");
					expect(eqCount == 1 && probe.Equipped.Count == 1 && ModArmorApi.GetArmorHealth(zIso, ModArmorSlot.Head) == 80, "E02 later ArmorEquipped subscribers and main flow still run after throwing subscriber");
					bool brThrew = false;
					bool remOk = false;
					try { remOk = ModArmorApi.RemoveArmor(zIso, ModArmorSlot.Head, ModArmorRemoveReason.Scripted); }
					catch (Exception) { brThrew = true; }
					expect(remOk && !brThrew && brCount == 1 && probe.Broken.Count == 1 && !ModArmorApi.HasArmor(zIso, ModArmorSlot.Head), "E03 throwing ArmorBroken subscriber isolated: remove succeeds, later subscribers + slot clear still happen");
					ModArmorEvents.ArmorEquipped -= throwEq;
					ModArmorEvents.ArmorEquipped -= countEq;
					ModArmorEvents.ArmorBroken -= throwBr;
					ModArmorEvents.ArmorBroken -= countBr;
					eqCount = 0; brCount = 0;
					ModArmorApi.EquipToSlot(zIso, ModArmorSlot.Head, "helm_b");
					ModArmorApi.RemoveArmor(zIso, ModArmorSlot.Head, ModArmorRemoveReason.Scripted);
					expect(eqCount == 0 && brCount == 0, "E04 handlers unsubscribed manually are no longer invoked");

					// 通过动态程序集以“另一个程序集”身份订阅；其静态方法只累加自身静态字段，再通过反射读取计数，
					// 以验证 RemoveHandlersFromAssembly 确实按“处理器所属程序集”卸载。
					int dynEqHits = 0, dynBrHits = 0;
					Assembly dynAsm = null;
					FieldInfo fieldEq = null, fieldBr = null;
					try
					{
						Type proxyType = EmitHandlerProxy(typeof(ModArmorSelfTest).Assembly.GetName().Name, "ArmorSelftestDynProxy");
						if (proxyType != null)
						{
							dynAsm = proxyType.Assembly;
							fieldEq = proxyType.GetField("EquippedHits", BindingFlags.Static | BindingFlags.Public);
							fieldBr = proxyType.GetField("BrokenHits", BindingFlags.Static | BindingFlags.Public);
							ModArmorEvents.ArmorEquipped += (Action<ModArmorEventArgs>)Delegate.CreateDelegate(typeof(Action<ModArmorEventArgs>), proxyType.GetMethod("OnEquipped", BindingFlags.Static | BindingFlags.Public));
							ModArmorEvents.ArmorBroken += (Action<ModArmorBrokenEventArgs>)Delegate.CreateDelegate(typeof(Action<ModArmorBrokenEventArgs>), proxyType.GetMethod("OnBroken", BindingFlags.Static | BindingFlags.Public));
						}
					}
					catch { dynAsm = null; }
					if (dynAsm == null || fieldEq == null || fieldBr == null)
					{
						expect(false, "E05 dynamic proxy assembly for RemoveHandlersFromAssembly test unavailable");
					}
					else
					{
						Zombie zDyn = NewZombie();
						eqCount = 0; brCount = 0;
						ModArmorEvents.ArmorEquipped += countEq;
						ModArmorEvents.ArmorBroken += countBr;
						bool dynEqOk = ModArmorApi.EquipToSlot(zDyn, ModArmorSlot.Head, "helm_b");
						bool dynBrOk = ModArmorApi.RemoveArmor(zDyn, ModArmorSlot.Head, ModArmorRemoveReason.Scripted);
						ModArmorEvents.ArmorEquipped -= countEq;
						ModArmorEvents.ArmorBroken -= countBr;
						dynEqHits = (int)fieldEq.GetValue(null);
						dynBrHits = (int)fieldBr.GetValue(null);
						expect(dynEqOk && dynBrOk && eqCount == 1 && brCount == 1 && dynEqHits == 1 && dynBrHits == 1, "E05 dynamic-assembly subscribers receive ArmorEquipped/ArmorBroken alongside local handlers");
						ModArmorEvents.RemoveHandlersFromAssembly(dynAsm);
						eqCount = 0; brCount = 0;
						ModArmorEvents.ArmorEquipped += countEq;
						ModArmorEvents.ArmorBroken += countBr;
						ModArmorApi.EquipToSlot(zDyn, ModArmorSlot.Head, "helm_b");
						ModArmorApi.RemoveArmor(zDyn, ModArmorSlot.Head, ModArmorRemoveReason.Scripted);
						ModArmorEvents.ArmorEquipped -= countEq;
						ModArmorEvents.ArmorBroken -= countBr;
						dynEqHits = (int)fieldEq.GetValue(null);
						dynBrHits = (int)fieldBr.GetValue(null);
						expect(dynEqHits == 1 && dynBrHits == 1 && eqCount == 1 && brCount == 1, "E06 RemoveHandlersFromAssembly(dynamicAsm) removes old handlers; proxy no longer invoked, live local handlers still invoked");
					}
					ModArmorEvents.RemoveHandlersFromAssembly(typeof(ModArmorSelfTest).Assembly);
					// 上面的按程序集卸载会连同 Probe 的订阅一起移除（Probe 也位于本程序集）；重新挂上以继续观察后续事件。
					probe.Detach();
					probe.Attach();

					// ============================================================
					// F) 击杀清池：ReleaseOnZombieDeath 清两槽、OnBreak(Killed)+Broken(Killed) 各一次、无粒子/声
					// ============================================================
					Recorder recKillH = new Recorder("killH");
					Recorder recKillS = new Recorder("killS");
					Reg(ids, "helm_kill", ModArmorSlot.Head, 80, recKillH, null, "st_kill_particle_xyz", "st_kill_sound_xyz", false, null);
					Reg(ids, "shield_kill", ModArmorSlot.Hand, 40, recKillS, null, "st_kill_particle_xyz", "st_kill_sound_xyz", false, null);
					Zombie zK = NewZombie();
					ModArmorApi.EquipToSlot(zK, ModArmorSlot.Head, "helm_kill");
					ModArmorApi.EquipToSlot(zK, ModArmorSlot.Hand, "shield_kill");
					ModArmorApi.SetArmorHealth(zK, ModArmorSlot.Head, 50);
					ModArmorApi.SetArmorHealth(zK, ModArmorSlot.Hand, 20);
					recKillH.Calls.Clear();
					recKillS.Calls.Clear();
					probe.Clear();
					string killLogBefore = ReadLog();
					ModArmorApi.ReleaseOnZombieDeath(zK);
					expect(!ModArmorApi.HasArmor(zK, ModArmorSlot.Head) && !ModArmorApi.HasArmor(zK, ModArmorSlot.Hand) && ModArmorApi.GetArmorHealth(zK, ModArmorSlot.Head) == -1 && ModArmorApi.GetArmorHealth(zK, ModArmorSlot.Hand) == -1 && ModArmorApi.GetArmor(zK, ModArmorSlot.Head) == null && ModArmorApi.GetArmor(zK, ModArmorSlot.Hand) == null, "F01 ReleaseOnZombieDeath clears both armor slots and queries return empty");
					expect(probe.Broken.Count == 2 && probe.Broken[0].Slot == ModArmorSlot.Head && probe.Broken[0].Reason == ModArmorRemoveReason.Killed && probe.Broken[0].ArmorId == Ns + "helm_kill" && probe.Broken[0].HealthBefore == 50 && probe.Broken[0].HealthAfter == 50 && probe.Broken[1].Slot == ModArmorSlot.Hand && probe.Broken[1].Reason == ModArmorRemoveReason.Killed && probe.Broken[1].ArmorId == Ns + "shield_kill" && probe.Broken[1].HealthBefore == 20 && probe.Broken[1].HealthAfter == 20, "F02 ArmorBroken(Killed) once per slot: Head 50/50 then Hand 20/20");
					expect(probe.Broken.Count == 2 && ReferenceEquals(probe.Broken[0].Zombie, zK) && ReferenceEquals(probe.Broken[1].Zombie, zK) && probe.Equipped.Count == 0 && probe.Absorbed.Count == 0 && probe.State.Count == 0, "F03 Killed emits only Broken per slot (no Equipped/Absorbed/State)");
					expect(recKillH.Count("break:killH:Killed:50/80") == 1 && recKillS.Count("break:killS:Killed:20/40") == 1 && recKillH.Count("break:") == 1 && recKillS.Count("break:") == 1, "F04 OnBreak(Killed) called exactly once per armor with ctx Health/MaxHealth 50/80 and 20/40");
					expect(recKillH.Count("state:") == 0 && recKillS.Count("state:") == 0 && recKillH.Count("steal:") == 0 && recKillS.Count("steal:") == 0, "F05 Killed calls OnBreak only (no OnStateChange/OnSteal)");
					expect(probe.Trace.Count == 2 && probe.Trace[0] == "broken:Head:Killed:" + Ns + "helm_kill" && probe.Trace[1] == "broken:Hand:Killed:" + Ns + "shield_kill", "F06 Killed trace: Head then Hand, one Broken each");

					probe.Clear();
					recKillH.Calls.Clear();
					recKillS.Calls.Clear();
					ModArmorApi.ReleaseOnZombieDeath(zK);
					expect(probe.Broken.Count == 0 && probe.Equipped.Count == 0 && probe.Absorbed.Count == 0 && probe.State.Count == 0 && recKillH.Calls.Count == 0 && recKillS.Calls.Count == 0, "F07 second ReleaseOnZombieDeath is a no-op (no duplicate events/callbacks)");
					expect(!ModArmorApi.RemoveArmor(zK, ModArmorSlot.Head, ModArmorRemoveReason.Killed) && !ModArmorApi.SetArmorHealth(zK, ModArmorSlot.Head, 10) && probe.Broken.Count == 0, "F08 post-kill remove/set return false and raise no events");
					string killLogAfter = ReadLog();
					string killDelta = killLogAfter.Length >= killLogBefore.Length ? killLogAfter.Substring(killLogBefore.Length) : killLogAfter;
					expect(killDelta.IndexOf("st_kill_particle_xyz", StringComparison.Ordinal) < 0 && killDelta.IndexOf("st_kill_sound_xyz", StringComparison.Ordinal) < 0 && probe.Broken.Count == 0, "F09 Killed emits no break particle/sound (no effect tokens appended since before death)");

					// ============================================================
					// G) 孤儿：注销定义后实例保留、可用、可移除；重新注册后回调/视觉恢复；池复用不携带旧防具
					// ============================================================
					Recorder recOrphan = new Recorder("orphan");
					Reg(ids, "helm_orphan", ModArmorSlot.Head, 50, recOrphan, States(1f, 0.5f), "st_orphan_particle_xyz", "st_orphan_sound_xyz", true, "Orphan Helm");
					Zombie zO = NewZombie();
					probe.Clear();
					bool g01Eq = ModArmorApi.EquipToSlot(zO, ModArmorSlot.Head, "helm_orphan");
					expect(g01Eq && ModArmorApi.GetArmorHealth(zO, ModArmorSlot.Head) == 50 && ModArmorApi.GetArmorStateIndex(zO, ModArmorSlot.Head) == 0, "G01 equip visual armor helm_orphan(50) on headless zombie (no reanim: warn only)");
					string gLog = ReadLog();
					expect(gLog.IndexOf("visual armor='armor_selftest:helm_orphan' zombie=Zombie slot=Head reason=no-reanimation", StringComparison.Ordinal) >= 0, "G01b Equip with Visual on headless zombie degrades gracefully: no-reanimation diagnostic logged");
					expect(recOrphan.Count("equip:orphan:armor_selftest:helm_orphan:50/50") == 1 && probe.Equipped.Count == 1, "G02 active definition: OnEquip + ArmorEquipped fired at equip");
					recOrphan.Calls.Clear();
					probe.Clear();
					expect(ModArmorRegistry.UnregisterArmor("armor_selftest:helm_orphan") && !ModArmorRegistry.UnregisterArmor("helm_orphan") && ModArmorRegistry.GetArmorById("helm_orphan") == null, "G03 UnregisterArmor(namespaced) true; repeated unregister false; lookup returns null");
					expect(ModArmorApi.HasArmor(zO, ModArmorSlot.Head) && ModArmorApi.GetArmorHealth(zO, ModArmorSlot.Head) == 50 && ModArmorApi.GetArmorStateIndex(zO, ModArmorSlot.Head) == 0, "G04 orphan instance kept after unregister: HasArmor true, health 50, state 0");
					ModArmorInfo oi = ModArmorApi.GetArmor(zO, ModArmorSlot.Head);
					expect(oi != null && oi.ArmorId == Ns + "helm_orphan" && oi.Name == "Orphan Helm" && oi.MaxHealth == 50 && oi.Slot == ModArmorSlot.Head && oi.StateIndex == 0 && !oi.Stealable, "G05 orphan GetArmor snapshot: instance retains old definition data (Name Orphan Helm, Slot Head), saved MaxHealth 50, ArmorId namespaced");
					expect(!ModArmorApi.Equip(zO, "helm_orphan") && ModArmorApi.GetArmorHealth(zO, ModArmorSlot.Head) == 50, "G06 Equip rejected while unregistered (orphan unaffected)");
					probe.Clear();
					recOrphan.Calls.Clear();
					int orphanDmg1 = ModZombieDamageApi.Damage(zO, 10);
					expect(orphanDmg1 == 10 && ModArmorApi.GetArmorHealth(zO, ModArmorSlot.Head) == 40 && ModArmorApi.GetArmorStateIndex(zO, ModArmorSlot.Head) == 0 && probe.Absorbed.Count == 1 && probe.Absorbed[0].Slot == ModArmorSlot.Head && probe.Absorbed[0].Absorbed == 10 && probe.Absorbed[0].HealthBefore == 50 && probe.Absorbed[0].HealthAfter == 40 && probe.Trace.Count == 1, "G07 orphan absorbs damage and dispatches ArmorAbsorbed (50->40, state stays 0)");
					expect(recOrphan.Calls.Count == 0 && probe.State.Count == 0 && probe.Broken.Count == 0, "G08 orphan inactive: no behaviour callbacks (OnStateChange/OnBreak) on damage");
					int orphanDmg2 = ModZombieDamageApi.Damage(zO, 20);
					expect(orphanDmg2 == 20 && ModArmorApi.GetArmorHealth(zO, ModArmorSlot.Head) == 20 && ModArmorApi.GetArmorStateIndex(zO, ModArmorSlot.Head) == 1, "G09 orphan absorbs 20: health 40->20 crosses state threshold 0.5 (state 0->1) numerically");
					expect(probe.State.Count == 1 && probe.State[0].Slot == ModArmorSlot.Head && probe.State[0].OldState == 0 && probe.State[0].NewState == 1 && probe.State[0].HealthBefore == 20 && probe.State[0].HealthAfter == 20 && probe.State[0].ArmorId == Ns + "helm_orphan", "G10 orphan still raises ArmorStateChanged event (state 0->1, health 20/20)");
					expect(recOrphan.Calls.Count == 0, "G11 orphan inactive: OnStateChange NOT called while unregistered");
					probe.Clear();
					recOrphan.Calls.Clear();
					bool orphanRemoved = ModArmorApi.RemoveArmor(zO, ModArmorSlot.Head, ModArmorRemoveReason.Scripted);
					expect(orphanRemoved && probe.Broken.Count == 1 && probe.Broken[0].Slot == ModArmorSlot.Head && probe.Broken[0].Reason == ModArmorRemoveReason.Scripted && probe.Broken[0].ArmorId == Ns + "helm_orphan" && probe.Broken[0].HealthBefore == 20 && probe.Broken[0].HealthAfter == 20 && !ModArmorApi.HasArmor(zO, ModArmorSlot.Head), "G12 RemoveArmor(Scripted) on orphan succeeds: Broken(Scripted) args health 20/20, slot cleared");
					expect(recOrphan.Calls.Count == 0, "G13 orphan removed: OnBreak NOT called (inactive definition) but Broken event fired");
					string orphanLog = ReadLog();
					expect(orphanLog.IndexOf("st_orphan_particle_xyz", StringComparison.Ordinal) >= 0, "G14 orphan removal attempts BreakParticleId: particle-missing diagnostic logged for helm_orphan");
					expect(orphanLog.IndexOf("st_orphan_sound_xyz", StringComparison.Ordinal) >= 0, "G15 orphan removal attempts BreakSoundId: sound-not-registered diagnostic logged for helm_orphan");

					// 重新注册：新定义对象 + 新回调 → 回填到已装备的孤儿实例；视觉路径恢复不崩
					Zombie zR = NewZombie();
					ModArmorDefinition regOrphanFirst = Reg(ids, "helm_orphan", ModArmorSlot.Head, 50, null, States(1f, 0.5f));
					expect(ModArmorApi.EquipToSlot(zR, ModArmorSlot.Head, "helm_orphan") && ModArmorApi.SetArmorHealth(zR, ModArmorSlot.Head, 30), "G16 re-register helm_orphan (50 hp, states 1/0.5) then fresh equip and set health 30");
					bool unreg2 = ModArmorRegistry.UnregisterArmor("helm_orphan");
					ModArmorInfo beforeReg = ModArmorApi.GetArmor(zR, ModArmorSlot.Head);
					Recorder recAgain = new Recorder("again");
					ModArmorDefinition regAgain = Reg(ids, "helm_orphan", ModArmorSlot.Head, 100, recAgain, States(1f, 0.5f), "st_again_particle_xyz", "st_again_sound_xyz", true, "Orphan Helm v2");
					probe.Clear();
					expect(unreg2 && beforeReg != null && beforeReg.MaxHealth == 50 && beforeReg.Health == 30 && regAgain != null && !ReferenceEquals(regAgain, regOrphanFirst) && regAgain.IsActive && !regOrphanFirst.IsActive && ReferenceEquals(ModArmorRegistry.GetArmorById("helm_orphan"), regAgain) && regAgain.Health == 100 && regAgain.Name == "Orphan Helm v2", "G17 re-register after unregister: new definition object replaces old (old IsActive=false, registry returns new, Health 100 / name v2); before reg orphan snapshot retained MaxHealth 50 / health 30");
					ModArmorInfo afterReg = ModArmorApi.GetArmor(zR, ModArmorSlot.Head);
					expect(afterReg != null && afterReg.ArmorId == Ns + "helm_orphan" && afterReg.Name == "Orphan Helm v2" && afterReg.MaxHealth == 100 && afterReg.Health == 30 && afterReg.StateIndex == 1 && ModArmorApi.GetArmorHealth(zR, ModArmorSlot.Head) == 30, "G18 re-registration rehydrates existing instance: Name/MaxHealth rebound (100), health kept 30, state recomputed (30<50 -> 1)");
					expect(recAgain.Calls.Count == 0 && probe.Equipped.Count == 0 && probe.State.Count == 0 && probe.Broken.Count == 0, "G19 rehydration does not call OnEquip or raise Equip/State/Broken events");
					string regLog = ReadLog();
					expect(regLog.IndexOf("visual armor='armor_selftest:helm_orphan' zombie=Zombie slot=Head reason=no-reanimation", StringComparison.Ordinal) >= 0, "G20 re-registration re-applies visual path on existing instance (headless: warn only, no crash)");
					recAgain.Calls.Clear();
					probe.Clear();
					int againRet = ModZombieDamageApi.Damage(zR, 40);
					expect(againRet == 40 && ModArmorApi.GetArmorHealth(zR, ModArmorSlot.Head) == -1 && zR.mBodyHealth == 990 && probe.Broken.Count == 1 && probe.Broken[0].Reason == ModArmorRemoveReason.Depleted && probe.Broken[0].Slot == ModArmorSlot.Head && probe.Absorbed.Count == 1 && probe.Absorbed[0].Absorbed == 30 && probe.Absorbed[0].Overflow == 10, "G21 after re-register: Damage 40 vs 30 -> absorbs 30, 10 overflows to body (1000->990), Broken(Depleted)");
					expect(recAgain.Count("break:again:Depleted:0/100") == 1 && probe.State.Count == 0, "G22 after re-register: OnBreak(Depleted) resumes with ctx 0/100; lethal damage from state 1 emits no StateChanged");
					string againLog = ReadLog();
					expect(againLog.IndexOf("st_again_particle_xyz", StringComparison.Ordinal) >= 0 && againLog.IndexOf("st_again_sound_xyz", StringComparison.Ordinal) >= 0, "G23 after re-register: break particle/sound paths attempted again for the reactivated armor");

					// 池复用：ReleaseOrphanedReferencesOnReset 直接清两槽，无事件、无粒子/声；之后重新 Equip 不继承旧防具/旧状态
					Zombie zP = NewZombie();
					ModArmorApi.EquipToSlot(zP, ModArmorSlot.Head, "helm_a");
					ModArmorApi.EquipToSlot(zP, ModArmorSlot.Hand, "shield_a");
					ModArmorApi.SetArmorHealth(zP, ModArmorSlot.Head, 31);
					probe.Clear();
					string resetLogBefore = ReadLog();
					ModArmorApi.ReleaseOrphanedReferencesOnReset(zP);
					expect(!ModArmorApi.HasArmor(zP, ModArmorSlot.Head) && !ModArmorApi.HasArmor(zP, ModArmorSlot.Hand) && ModArmorApi.GetArmorHealth(zP, ModArmorSlot.Head) == -1 && ModArmorApi.GetArmorHealth(zP, ModArmorSlot.Hand) == -1, "G24 ReleaseOrphanedReferencesOnReset clears both armor slots");
					string resetDelta = ReadLog();
					resetDelta = resetDelta.Length >= resetLogBefore.Length ? resetDelta.Substring(resetLogBefore.Length) : resetDelta;
					expect(probe.Equipped.Count == 0 && probe.Absorbed.Count == 0 && probe.State.Count == 0 && probe.Broken.Count == 0 && resetDelta.IndexOf("st_replace_particle_xyz", StringComparison.Ordinal) < 0 && resetDelta.IndexOf("st_replace_sound_xyz", StringComparison.Ordinal) < 0, "G25 pool reset release emits no armor events and no break particle/sound");
					probe.Clear();
					expect(ModArmorApi.EquipToSlot(zP, ModArmorSlot.Head, "helm_a") && ModArmorApi.GetArmorHealth(zP, ModArmorSlot.Head) == 100 && ModArmorApi.GetArmorStateIndex(zP, ModArmorSlot.Head) == 0 && !ModArmorApi.HasArmor(zP, ModArmorSlot.Hand) && probe.Equipped.Count == 1 && probe.Broken.Count == 0 && probe.State.Count == 0, "G26 pool reuse after reset: fresh Head armor starts full 100/state 0, old Hand armor not carried over");

					// ============================================================
					// H) 存档 v3：头/手 ID+非满血 roundtrip、缺槽保持空、未注册 ID 作孤儿恢复并在重注册后绑定定义、v2 旧段兼容
					// ============================================================
					Reg(ids, "helm_save", ModArmorSlot.Head, 120, null, States(1f, 0.5f));
					Reg(ids, "shield_save", ModArmorSlot.Hand, 80);
					Board srcBoard = NewBoard();
					Zombie s1 = NewZombie(); s1.ModSaveId = 101; srcBoard.mZombies.Add(s1);
					Zombie s2 = NewZombie(); s2.ModSaveId = 102; srcBoard.mZombies.Add(s2);
					Zombie s3 = NewZombie(); s3.ModSaveId = 103; srcBoard.mZombies.Add(s3);
					expect(ModArmorApi.EquipToSlot(s1, ModArmorSlot.Head, "helm_save") && ModArmorApi.EquipToSlot(s1, ModArmorSlot.Hand, "shield_save") && ModArmorApi.EquipToSlot(s2, ModArmorSlot.Head, "helm_save"), "H01 equip save zombies: s1 Head+Hand, s2 Head only, s3 none");
					expect(ModArmorApi.SetArmorHealth(s1, ModArmorSlot.Head, 70) && ModArmorApi.SetArmorHealth(s1, ModArmorSlot.Hand, 25) && ModArmorApi.SetArmorHealth(s2, ModArmorSlot.Head, 33), "H02 set non-full armor health: s1 70/25, s2 33");
					Sexy.Buffer saveBuf = new Sexy.Buffer();
					saveBuf.WriteLong(0x309);
					ModSavePersistence.WriteSection(saveBuf, srcBoard);
					byte[] rawSave = new byte[saveBuf.mData.Length];
					Array.Copy(saveBuf.mData.GetBuffer(), rawSave, rawSave.Length);
					int savePrefix = rawSave.Length >= 4 ? BitConverter.ToInt32(rawSave, 0) : 0;
					int saveMagic = rawSave.Length >= 16 ? BitConverter.ToInt32(rawSave, 4) : 0;
					int saveVersion = rawSave.Length >= 20 ? BitConverter.ToInt32(rawSave, 8) : 0;
					saveBuf.SeekFront();
					int saveHead = saveBuf.ReadLong();
					ModSaveLoadedData loadedSave = ModSavePersistence.ReadSection(saveBuf);
					SavedArmorState rec1 = loadedSave.ArmorItems.Find(delegate(SavedArmorState x) { return x.EntityId == 101; });
					SavedArmorState rec2 = loadedSave.ArmorItems.Find(delegate(SavedArmorState x) { return x.EntityId == 102; });
					SavedArmorState rec3 = loadedSave.ArmorItems.Find(delegate(SavedArmorState x) { return x.EntityId == 103; });
					expect(saveHead == 0x309 && savePrefix == 0x309 && saveMagic == ModSavePersistence.SectionMagic && saveVersion == ModSavePersistence.SectionVersion && saveVersion >= 3 && loadedSave.HadSection, "H03 section v4 appended after prefix 0x309: magic/current version parsed, v3 armor tail readable, HadSection true");
					expect(loadedSave.ArmorItems.Count == 2 && rec1 != null && rec1.HeadId == Ns + "helm_save" && rec1.HeadHealth == 70 && rec1.HandId == Ns + "shield_save" && rec1.HandHealth == 25, "H04 saved record s1: Head helm_save hp70 + Hand shield_save hp25");
					expect(rec2 != null && rec2.HeadId == Ns + "helm_save" && rec2.HeadHealth == 33 && rec2.HandId == string.Empty && rec2.HandHealth == 0 && rec3 == null, "H05 saved record s2 only Head hp33 (missing Hand empty/0); zombie s3 without armor has no record");
					Board dstBoard = NewBoard();
					Zombie d1 = NewZombie(); d1.ModSaveId = 101; dstBoard.mZombies.Add(d1);
					Zombie d2 = NewZombie(); d2.ModSaveId = 102; dstBoard.mZombies.Add(d2);
					Zombie d3 = NewZombie(); d3.ModSaveId = 103; dstBoard.mZombies.Add(d3);
					probe.Clear();
					ModSavePersistence.ApplyLoaded(dstBoard, loadedSave);
					expect(ModArmorApi.GetArmorHealth(d1, ModArmorSlot.Head) == 70 && ModArmorApi.GetArmorHealth(d1, ModArmorSlot.Hand) == 25, "H06 ApplyLoaded restores d1 Head hp70 / Hand hp25");
					ModArmorInfo dih = ModArmorApi.GetArmor(d1, ModArmorSlot.Head);
					ModArmorInfo did = ModArmorApi.GetArmor(d1, ModArmorSlot.Hand);
					expect(dih != null && dih.ArmorId == Ns + "helm_save" && dih.MaxHealth == 120 && dih.Slot == ModArmorSlot.Head && dih.StateIndex == 0 && did != null && did.ArmorId == Ns + "shield_save" && did.MaxHealth == 80 && did.Slot == ModArmorSlot.Hand && did.StateIndex == 0, "H07 restored d1 bound to active definitions: MaxHealth 120/80 (not saved hp), correct slots, states computed");
					expect(ModArmorApi.GetArmorHealth(d2, ModArmorSlot.Head) == 33 && ModArmorApi.GetArmor(d2, ModArmorSlot.Head) != null && ModArmorApi.GetArmor(d2, ModArmorSlot.Head).MaxHealth == 120 && !ModArmorApi.HasArmor(d2, ModArmorSlot.Hand) && ModArmorApi.GetArmorHealth(d2, ModArmorSlot.Hand) == -1 && ModArmorApi.GetArmor(d2, ModArmorSlot.Hand) == null, "H08 restored d2 Head hp33/Max120; missing Hand slot remains empty");
					expect(!ModArmorApi.HasArmor(d3, ModArmorSlot.Head) && !ModArmorApi.HasArmor(d3, ModArmorSlot.Hand) && ModArmorApi.GetArmorHealth(d3, ModArmorSlot.Head) == -1 && ModArmorApi.GetArmorHealth(d3, ModArmorSlot.Hand) == -1, "H09 zombie with no saved armor stays empty after ApplyLoaded");
					expect(probe.Equipped.Count == 0 && probe.Absorbed.Count == 0 && probe.State.Count == 0 && probe.Broken.Count == 0, "H10 ApplyLoaded armor restore is silent (no Equip/Absorbed/State/Broken events)");
					probe.Clear();
					int restoredRet = ModZombieDamageApi.Damage(d1, 30);
					expect(restoredRet == 30 && d1.mBodyHealth == 1000 && ModArmorApi.GetArmorHealth(d1, ModArmorSlot.Hand) == -1 && ModArmorApi.GetArmorHealth(d1, ModArmorSlot.Head) == 65 && probe.Absorbed.Count == 2 && probe.Absorbed[0].Slot == ModArmorSlot.Hand && probe.Absorbed[0].Absorbed == 25 && probe.Absorbed[0].Overflow == 5 && probe.Absorbed[1].Slot == ModArmorSlot.Head && probe.Absorbed[1].Absorbed == 5 && probe.Broken.Count == 1 && probe.Broken[0].Slot == ModArmorSlot.Hand && probe.Broken[0].Reason == ModArmorRemoveReason.Depleted, "H11 restored d1 armor works through Damage: Hand 25 breaks, Head 70->65 absorbs 5, body stays 1000");

					// 未注册 ID 作为孤儿恢复，重新注册后绑定定义
					Reg(ids, "helm_save_orphan", ModArmorSlot.Head, 90);
					Reg(ids, "shield_save_orphan", ModArmorSlot.Hand, 50);
					Board srcOBoard = NewBoard();
					Zombie so = NewZombie(); so.ModSaveId = 201; srcOBoard.mZombies.Add(so);
					expect(ModArmorApi.EquipToSlot(so, ModArmorSlot.Head, "helm_save_orphan") && ModArmorApi.EquipToSlot(so, ModArmorSlot.Hand, "shield_save_orphan") && ModArmorApi.SetArmorHealth(so, ModArmorSlot.Head, 40) && ModArmorApi.SetArmorHealth(so, ModArmorSlot.Hand, 12), "H12 equip orphan-save zombie: Head helm_save_orphan 40/90, Hand shield_save_orphan 12/50");
					expect(ModArmorRegistry.UnregisterArmor("helm_save_orphan") && ModArmorRegistry.UnregisterArmor("shield_save_orphan"), "H13 unregister both definitions before saving (instances become orphans)");
					Sexy.Buffer orphanBuf = new Sexy.Buffer();
					orphanBuf.WriteLong(0x309);
					ModSavePersistence.WriteSection(orphanBuf, srcOBoard);
					orphanBuf.SeekFront();
					orphanBuf.ReadLong();
					ModSaveLoadedData orphanLoaded = ModSavePersistence.ReadSection(orphanBuf);
					SavedArmorState ore = orphanLoaded.ArmorItems.Find(delegate(SavedArmorState x) { return x.EntityId == 201; });
					expect(orphanLoaded.HadSection && ore != null && ore.HeadId == Ns + "helm_save_orphan" && ore.HeadHealth == 40 && ore.HandId == Ns + "shield_save_orphan" && ore.HandHealth == 12, "H14 orphan instances' armor still serialized (head 40, hand 12) with unregistered ids");
					Board dstOBoard = NewBoard();
					Zombie doz = NewZombie(); doz.ModSaveId = 201; dstOBoard.mZombies.Add(doz);
					ModSavePersistence.ApplyLoaded(dstOBoard, orphanLoaded);
					expect(ModArmorApi.HasArmor(doz, ModArmorSlot.Head) && ModArmorApi.HasArmor(doz, ModArmorSlot.Hand) && ModArmorApi.GetArmorHealth(doz, ModArmorSlot.Head) == 40 && ModArmorApi.GetArmorHealth(doz, ModArmorSlot.Hand) == 12, "H15 unregistered saved ids restored as orphans with saved health 40/12");
					ModArmorInfo oih = ModArmorApi.GetArmor(doz, ModArmorSlot.Head);
					ModArmorInfo oid = ModArmorApi.GetArmor(doz, ModArmorSlot.Hand);
					expect(oih != null && oih.ArmorId == Ns + "helm_save_orphan" && oih.MaxHealth == 40 && oih.Name == Ns + "helm_save_orphan" && oih.Slot == ModArmorSlot.Head && oih.StateIndex == 0 && oid != null && oid.ArmorId == Ns + "shield_save_orphan" && oid.MaxHealth == 12 && oid.Name == Ns + "shield_save_orphan" && oid.Slot == ModArmorSlot.Hand, "H16 orphan-restored snapshot: MaxHealth falls back to saved health (40/12), Name/ArmorId=namespaced id, state 0");
					expect(!ModArmorApi.Equip(doz, "helm_save_orphan") && ModArmorApi.GetArmorHealth(doz, ModArmorSlot.Head) == 40, "H17 Equip rejected while saved orphan still unregistered");
					probe.Clear();
					int orphanRestoredRet = ModZombieDamageApi.Damage(doz, 10);
					expect(orphanRestoredRet == 10 && doz.mBodyHealth == 1000 && ModArmorApi.GetArmorHealth(doz, ModArmorSlot.Hand) == 2 && ModArmorApi.GetArmorHealth(doz, ModArmorSlot.Head) == 40 && probe.Absorbed.Count == 1 && probe.Absorbed[0].Slot == ModArmorSlot.Hand && probe.Absorbed[0].Absorbed == 10 && probe.Broken.Count == 0 && probe.Equipped.Count == 0, "H18 orphan-restored armor absorbs damage (Hand 12->2) and dispatches ArmorAbsorbed; no Equip events");
					Recorder recHyd = new Recorder("hyd");
					ModArmorDefinition regHydH = Reg(ids, "helm_save_orphan", ModArmorSlot.Head, 100, recHyd, States(1f, 0.36f), "st_hyd_particle", "st_hyd_sound", false, "Hydrated Helm");
					ModArmorDefinition regHydD = Reg(ids, "shield_save_orphan", ModArmorSlot.Hand, 50, null, null, null, null, false, "Hydrated Shield");
					expect(regHydH != null && regHydD != null && regHydH.IsActive && regHydD.IsActive, "H19 re-register orphan ids with new definitions (Head 100 hp states 1/0.36, Hand 50)");
					ModArmorInfo hih = ModArmorApi.GetArmor(doz, ModArmorSlot.Head);
					ModArmorInfo hid = ModArmorApi.GetArmor(doz, ModArmorSlot.Hand);
					expect(hih != null && hih.ArmorId == Ns + "helm_save_orphan" && hih.MaxHealth == 100 && hih.Name == "Hydrated Helm" && hih.Health == 40 && hih.StateIndex == 0 && hid != null && hid.ArmorId == Ns + "shield_save_orphan" && hid.MaxHealth == 50 && hid.Name == "Hydrated Shield" && hid.Health == 2 && ModArmorApi.GetArmorHealth(doz, ModArmorSlot.Head) == 40 && ModArmorApi.GetArmorHealth(doz, ModArmorSlot.Hand) == 2, "H20 re-registration hydrates restored orphan instances: definitions bound, MaxHealth 100/50, health kept 40/2, Head state recomputed to 0 (40>=36)");
					expect(probe.Equipped.Count == 0 && probe.State.Count == 0 && probe.Broken.Count == 0 && recHyd.Count("equip:") == 0 && recHyd.Count("state:") == 0 && recHyd.Count("break:") == 0, "H21 hydration raises no Equip/State/Broken events and calls no behaviour methods");
					probe.Clear();
					recHyd.Calls.Clear();
					int hydRet = ModZombieDamageApi.Damage(doz, 10);
					expect(hydRet == 10 && doz.mBodyHealth == 1000 && ModArmorApi.GetArmorHealth(doz, ModArmorSlot.Hand) == -1 && ModArmorApi.GetArmorHealth(doz, ModArmorSlot.Head) == 32 && ModArmorApi.GetArmorStateIndex(doz, ModArmorSlot.Head) == 1, "H22 hydrated armor: Hand 2 absorbs 2 then breaks; remaining 8 hits Head 40->32, crosses 36 threshold into state 1");
					expect(probe.Absorbed.Count == 2 && probe.Absorbed[0].Slot == ModArmorSlot.Hand && probe.Absorbed[0].Absorbed == 2 && probe.Absorbed[0].Overflow == 8 && probe.Absorbed[1].Slot == ModArmorSlot.Head && probe.Absorbed[1].Absorbed == 8 && probe.Absorbed[1].HealthBefore == 40 && probe.Absorbed[1].HealthAfter == 32, "H23 hydrated absorption: Hand 2/overflow 8, Head 8 (40->32)");
					expect(probe.Broken.Count == 1 && probe.Broken[0].Slot == ModArmorSlot.Hand && probe.Broken[0].Reason == ModArmorRemoveReason.Depleted && probe.Broken[0].ArmorId == Ns + "shield_save_orphan" && probe.Broken[0].HealthBefore == 0 && probe.State.Count == 1 && probe.State[0].Slot == ModArmorSlot.Head && probe.State[0].OldState == 0 && probe.State[0].NewState == 1 && probe.State[0].HealthBefore == 32 && probe.State[0].HealthAfter == 32, "H24 hydrated events: Broken(Hand,Depleted) + StateChanged(Head 0->1, health 32/32)");
					expect(recHyd.Count("state:hyd:0>1:32/100") == 1 && recHyd.Count("break:") == 0 && recHyd.Count("equip:") == 0, "H25 hydrated behaviour: OnStateChange resumes once (0->1, 32/100); shield def has no behaviour so no OnBreak; no OnEquip");

					// v2 旧段：无 armor tail，仍应读出且 ArmorItems 为空；旧档数据其余照常可用
					Sexy.Buffer v2Buf = new Sexy.Buffer();
					v2Buf.WriteLong(0x309);
					v2Buf.WriteLong(ModSavePersistence.SectionMagic);
					v2Buf.WriteLong(2);
					v2Buf.WriteLong(16);
					v2Buf.WriteLong(0); v2Buf.WriteLong(0); v2Buf.WriteLong(0); v2Buf.WriteLong(0);
					v2Buf.SeekFront();
					int v2Head = v2Buf.ReadLong();
					ModSaveLoadedData v2Loaded = ModSavePersistence.ReadSection(v2Buf);
					expect(v2Head == 0x309 && v2Loaded.HadSection && v2Loaded.ArmorItems.Count == 0 && v2Loaded.BoardItems.Count == 0 && v2Loaded.EntityItems.Count == 0 && v2Loaded.SysItems.Count == 0, "H26 v2 legacy section (no armor tail): read succeeds with HadSection true and ArmorItems empty");
					Board v2Board = NewBoard();
					Zombie v2z = NewZombie(); v2z.ModSaveId = 301; v2Board.mZombies.Add(v2z);
					probe.Clear();
					ModSavePersistence.ApplyLoaded(v2Board, v2Loaded);
					expect(!ModArmorApi.HasArmor(v2z, ModArmorSlot.Head) && !ModArmorApi.HasArmor(v2z, ModArmorSlot.Hand) && ModArmorApi.GetArmorHealth(v2z, ModArmorSlot.Head) == -1 && ModArmorApi.GetArmorHealth(v2z, ModArmorSlot.Hand) == -1 && probe.Equipped.Count == 0 && probe.Broken.Count == 0, "H27 ApplyLoaded with v2 data leaves zombie armor slots empty and emits no armor events");

					// I) 池复用补充：直接调用 Zombie.Reset()（需补 mFollowerZombieID 数组；失败则记录为未测风险，不影响 H 之前断言）
					try
					{
						Zombie zReset = NewZombie();
						ModArmorApi.EquipToSlot(zReset, ModArmorSlot.Head, "helm_a");
						ModArmorApi.EquipToSlot(zReset, ModArmorSlot.Hand, "shield_a");
						ModArmorApi.SetArmorHealth(zReset, ModArmorSlot.Head, 31);
						FieldInfo followerField = typeof(Zombie).GetField("mFollowerZombieID", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
						MethodInfo resetMethod = typeof(Zombie).GetMethod("Reset", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
						if (followerField == null || resetMethod == null)
						{
							resetNote = "Zombie.Reset headless skipped: reflection member unavailable";
						}
						else
						{
							followerField.SetValue(zReset, new Zombie[4]);
							probe.Clear();
							recKillH.Calls.Clear();
							recKillS.Calls.Clear();
							bool resetInvoked = false;
							try { resetMethod.Invoke(zReset, null); resetInvoked = true; }
							catch (TargetInvocationException tie)
							{
								Exception inner = tie.InnerException ?? tie;
								resetNote = "Zombie.Reset headless skipped: " + inner.GetType().Name + ": " + inner.Message;
							}
							catch (Exception rex) { resetNote = "Zombie.Reset headless skipped: " + rex.GetType().Name + ": " + rex.Message; }
							if (resetInvoked)
							{
								expect(!ModArmorApi.HasArmor(zReset, ModArmorSlot.Head) && !ModArmorApi.HasArmor(zReset, ModArmorSlot.Hand) && ModArmorApi.GetArmorHealth(zReset, ModArmorSlot.Head) == -1 && ModArmorApi.GetArmorHealth(zReset, ModArmorSlot.Hand) == -1, "I01 Zombie.Reset() clears both armor slots");
								expect(probe.Broken.Count == 0 && probe.State.Count == 0 && probe.Equipped.Count == 0 && probe.Absorbed.Count == 0, "I02 Zombie.Reset() clears armor silently (no armor events)");
								bool reEq = ModArmorApi.EquipToSlot(zReset, ModArmorSlot.Head, "helm_a");
								expect(reEq && ModArmorApi.GetArmorHealth(zReset, ModArmorSlot.Head) == 100 && ModArmorApi.GetArmorStateIndex(zReset, ModArmorSlot.Head) == 0 && !ModArmorApi.HasArmor(zReset, ModArmorSlot.Hand), "I03 pooled zombie re-equipped after Reset starts fresh Head 100/state 0, no stale Hand armor");
							}
						}
					}
					catch (Exception rex) { resetNote = "Zombie.Reset optional test error: " + rex.GetType().Name + ": " + rex.Message; }

					// ============================================================
					// J) 同 Id 热替换回归（sRetired 已移除）：对已有装备的 active Id 再次 RegisterArmor
					//    新定义对象替换旧对象（旧 IsActive=false），live 实例按 ArmorId 重绑：
					//    MaxHealth 更新、当前 Health 保留或在超上限时夹紧、StateIndex 静默重算；
					//    新 Behaviour 接管 OnStateChange/OnBreak，旧 Behaviour 不再被调用；破粒子/音效用新 Id。
					// ============================================================
					Recorder recHotOld = new Recorder("hotOld");
					Recorder recHotNew = new Recorder("hotNew");
					ModArmorDefinition defHotOld = Reg(ids, "helm_hot", ModArmorSlot.Head, 100, recHotOld, States(1f, 0.5f), "st_hot_old_particle", "st_hot_old_sound", false, "Hot Helm");
					Zombie zHotA = NewZombie();
					Zombie zHotB = NewZombie();
					expect(defHotOld != null && defHotOld.IsActive && ModArmorApi.EquipToSlot(zHotA, ModArmorSlot.Head, "helm_hot") && ModArmorApi.EquipToSlot(zHotB, ModArmorSlot.Head, "helm_hot") && ModArmorApi.SetArmorHealth(zHotA, ModArmorSlot.Head, 80) && ModArmorApi.SetArmorHealth(zHotB, ModArmorSlot.Head, 30), "J01 old active def helm_hot (100 hp, states 1/0.5): equip two zombies, health 80 (state 0) and 30 (state 1)");
					expect(recHotOld.Count("equip:hotOld:") == 2 && recHotOld.Count("state:hotOld:0>1:30/100") == 1 && ModArmorApi.GetArmorStateIndex(zHotB, ModArmorSlot.Head) == 1, "J02 old behaviour active before re-registration: 2 OnEquip, 1 OnStateChange (30<50 -> state 1)");
					probe.Clear();
					recHotOld.Calls.Clear();
					recHotNew.Calls.Clear();
					string hotLogBefore = ReadLog();
					ModArmorDefinition defHotNew = Reg(ids, "helm_hot", ModArmorSlot.Head, 60, recHotNew, States(1f, 0.5f), "st_hot_new_particle", "st_hot_new_sound", true, "Hot Helm v2");
					expect(!ReferenceEquals(defHotNew, defHotOld) && defHotNew.IsActive && !defHotOld.IsActive && ReferenceEquals(ModArmorRegistry.GetArmorById("helm_hot"), defHotNew) && !ReferenceEquals(ModArmorRegistry.GetArmorById("helm_hot"), defHotOld), "J03 active Id re-register replaces definition object: returned/new registry def active, old def IsActive=false, registry no longer returns old def");
					ModArmorInfo hotA = ModArmorApi.GetArmor(zHotA, ModArmorSlot.Head);
					ModArmorInfo hotB = ModArmorApi.GetArmor(zHotB, ModArmorSlot.Head);
					expect(hotA != null && hotA.ArmorId == Ns + "helm_hot" && hotA.Name == "Hot Helm v2" && hotA.MaxHealth == 60 && hotA.Health == 60 && hotA.StateIndex == 0 && hotB != null && hotB.ArmorId == Ns + "helm_hot" && hotB.Name == "Hot Helm v2" && hotB.MaxHealth == 60 && hotB.Health == 30 && hotB.StateIndex == 0 && ModArmorApi.GetArmorHealth(zHotA, ModArmorSlot.Head) == 60 && ModArmorApi.GetArmorHealth(zHotB, ModArmorSlot.Head) == 30, "J04 live instances rebound to new def: zHotA 80 clamps to new MaxHealth 60 (state 0); zHotB keeps 30/60, state recomputed 1->0 silently");
					expect(probe.Equipped.Count == 0 && probe.Absorbed.Count == 0 && probe.State.Count == 0 && probe.Broken.Count == 0 && recHotOld.Calls.Count == 0 && recHotNew.Calls.Count == 0, "J05 active re-registration rehydration raises no Equip/Absorbed/State/Broken events and calls neither old nor new behaviour");
					string hotLogAfter = ReadLog();
					string hotLogDelta = hotLogAfter.Length >= hotLogBefore.Length ? hotLogAfter.Substring(hotLogBefore.Length) : hotLogAfter;
					expect(hotLogDelta.IndexOf("visual armor='armor_selftest:helm_hot' zombie=Zombie slot=Head reason=no-reanimation", StringComparison.Ordinal) >= 0, "J06 active re-registration re-applies visual path to live instances (headless warn only, no crash)");
					probe.Clear();
					recHotOld.Calls.Clear();
					recHotNew.Calls.Clear();
					int hotDmg1 = ModZombieDamageApi.Damage(zHotB, 5);
					expect(hotDmg1 == 5 && zHotB.mBodyHealth == 1000 && ModArmorApi.GetArmorHealth(zHotB, ModArmorSlot.Head) == 25 && ModArmorApi.GetArmorStateIndex(zHotB, ModArmorSlot.Head) == 1, "J07 after hot replace: Damage(zHotB,5) -> 30->25 crosses new threshold 30 (state 0->1), body untouched");
					expect(probe.Absorbed.Count == 1 && probe.Absorbed[0].Absorbed == 5 && probe.Absorbed[0].Overflow == 0 && probe.State.Count == 1 && probe.State[0].OldState == 0 && probe.State[0].NewState == 1 && probe.State[0].HealthBefore == 25 && probe.State[0].HealthAfter == 25, "J08 after hot replace: ArmorAbsorbed(5/0) then StateChanged 0->1 (health 25/25)");
					expect(recHotNew.Count("state:hotNew:0>1:25/60") == 1 && recHotNew.Count("equip:") == 0 && recHotOld.Count("state:") == 0 && recHotOld.Count("equip:") == 0 && recHotOld.Count("break:") == 0, "J09 new Behaviour receives OnStateChange(0->1, 25/60); old Behaviour receives nothing");
					probe.Clear();
					recHotOld.Calls.Clear();
					recHotNew.Calls.Clear();
					string hotBreakLogBefore = ReadLog();
					int hotDmg2 = ModZombieDamageApi.Damage(zHotB, 30);
					expect(hotDmg2 == 30 && ModArmorApi.GetArmorHealth(zHotB, ModArmorSlot.Head) == -1 && !ModArmorApi.HasArmor(zHotB, ModArmorSlot.Head) && zHotB.mBodyHealth == 995, "J10 after hot replace: Damage(zHotB,30) vs 25 -> absorbs 25, overflow 5 to body (1000->995), Head breaks and slot clears");
					expect(probe.Absorbed.Count == 1 && probe.Absorbed[0].Slot == ModArmorSlot.Head && probe.Absorbed[0].Absorbed == 25 && probe.Absorbed[0].Overflow == 5 && probe.Absorbed[0].HealthBefore == 25 && probe.Absorbed[0].HealthAfter == 0, "J11 hot-replaced armor absorption args: Head 25 absorbed / 5 overflow before 25 after 0");
					expect(probe.Broken.Count == 1 && probe.Broken[0].Slot == ModArmorSlot.Head && probe.Broken[0].Reason == ModArmorRemoveReason.Depleted && probe.Broken[0].ArmorId == Ns + "helm_hot" && probe.Broken[0].HealthBefore == 0 && probe.Broken[0].HealthAfter == 0 && probe.State.Count == 0, "J12 hot-replaced armor Broken(Depleted) with new def ArmorId, health 0/0; lethal hit from state 1 emits no StateChanged");
					expect(recHotNew.Count("break:hotNew:Depleted:0/60") == 1 && recHotOld.Count("break:") == 0 && recHotOld.Count("state:") == 0, "J13 new Behaviour receives OnBreak(Depleted, 0/60); old Behaviour receives nothing");
					string hotBreakLogAfter = ReadLog();
					string hotBreakDelta = hotBreakLogAfter.Length >= hotBreakLogBefore.Length ? hotBreakLogAfter.Substring(hotBreakLogBefore.Length) : hotBreakLogAfter;
					expect(hotBreakDelta.IndexOf("st_hot_new_particle", StringComparison.Ordinal) >= 0 && hotBreakDelta.IndexOf("st_hot_new_sound", StringComparison.Ordinal) >= 0, "J14 break uses new definition's BreakParticleId/BreakSoundId (new particle/sound diagnostics logged)");
					expect(hotBreakDelta.IndexOf("st_hot_old_particle", StringComparison.Ordinal) < 0 && hotBreakDelta.IndexOf("st_hot_old_sound", StringComparison.Ordinal) < 0, "J15 break does not use old definition's particle/sound ids");
					expect(ModArmorApi.GetArmorHealth(zHotA, ModArmorSlot.Head) == 60 && ModArmorApi.GetArmorStateIndex(zHotA, ModArmorSlot.Head) == 0 && ModArmorApi.GetArmor(zHotA, ModArmorSlot.Head).Name == "Hot Helm v2", "J16 second live instance zHotA remains bound to new def at 60/60 state 0 (not affected by zHotB break)");
					expect(ModArmorRegistry.UnregisterArmor("helm_hot") && !defHotNew.IsActive && !defHotOld.IsActive && ModArmorRegistry.GetArmorById("helm_hot") == null, "J17 unregister removes new def from registry: both old and new IsActive=false");

					// ============================================================
					// K) SetArmorHealth(...,0) 重入回归：归零触发的 ArmorStateChanged 一次性处理器在回调内
					//    把同一实例治回 >0；外层不得再误走 Depleted 移除，应保留装甲并返回 true、无 Broken；
					//    处理器自行退订后，下一次正常归零仍应走 Broken(Depleted)。
					// ============================================================
					Reg(ids, "helm_reentrant", ModArmorSlot.Head, 100, null, States(1f, 0.6f, 0.3f));
					Zombie zRe = NewZombie();
					expect(ModArmorApi.EquipToSlot(zRe, ModArmorSlot.Head, "helm_reentrant") && ModArmorApi.SetArmorHealth(zRe, ModArmorSlot.Head, 70) && ModArmorApi.GetArmorStateIndex(zRe, ModArmorSlot.Head) == 0, "K01 reentrant fixture: helm_reentrant 100 hp states 1/0.6/0.3 equipped, health 70 at state 0");
					probe.Clear();
					int reentrantHealCalls = 0;
					bool reentrantInnerReturn = false;
					int reentrantInnerHealth = -1;
					Action<ModArmorStateEventArgs> healOnZero = null;
					healOnZero = delegate(ModArmorStateEventArgs e)
					{
						if (e.Slot != ModArmorSlot.Head || e.NewState != 2) return;
						reentrantHealCalls++;
						// 一次性：先退订，再在回调内把同一实例从 0 治回 15（15% -> 仍落在 state 2，内层不再触发状态事件）
						ModArmorEvents.ArmorStateChanged -= healOnZero;
						reentrantInnerReturn = ModArmorApi.SetArmorHealth(zRe, ModArmorSlot.Head, 15);
						reentrantInnerHealth = ModArmorApi.GetArmorHealth(zRe, ModArmorSlot.Head);
					};
					bool reentrantOuter = false;
					ModArmorEvents.ArmorStateChanged += healOnZero;
					try
					{
						reentrantOuter = ModArmorApi.SetArmorHealth(zRe, ModArmorSlot.Head, 0);
					}
					finally
					{
						ModArmorEvents.ArmorStateChanged -= healOnZero;
					}
					ModArmorInfo reInfo = ModArmorApi.GetArmor(zRe, ModArmorSlot.Head);
					expect(reentrantHealCalls == 1 && reentrantInnerReturn && reentrantInnerHealth == 15, "K02 reentrant handler fired once: inner SetArmorHealth(zRe,Head,15) returned true and health is 15");
					expect(reentrantOuter && ModArmorApi.HasArmor(zRe, ModArmorSlot.Head) && reInfo != null && reInfo.Health == 15 && reInfo.MaxHealth == 100 && reInfo.StateIndex == 2 && ModArmorApi.GetArmorHealth(zRe, ModArmorSlot.Head) == 15 && ModArmorApi.GetArmorStateIndex(zRe, ModArmorSlot.Head) == 2, "K03 outer SetArmorHealth(0) returns true and keeps armor: healed instance stays at 15/100 state 2 (not removed as Depleted)");
					expect(probe.State.Count == 1 && probe.State[0].Slot == ModArmorSlot.Head && probe.State[0].OldState == 0 && probe.State[0].NewState == 2 && probe.State[0].HealthBefore == 0 && probe.State[0].HealthAfter == 0 && probe.Broken.Count == 0 && probe.Equipped.Count == 0 && probe.Absorbed.Count == 0, "K04 reentrant heal: exactly one StateChanged (0->2, observed health 0/0), no Broken/Equip/Absorbed events");
					probe.Clear();
					bool re70 = ModArmorApi.SetArmorHealth(zRe, ModArmorSlot.Head, 70);
					int reAfter70 = ModArmorApi.GetArmorHealth(zRe, ModArmorSlot.Head);
					int reState70 = ModArmorApi.GetArmorStateIndex(zRe, ModArmorSlot.Head);
					bool reZero = ModArmorApi.SetArmorHealth(zRe, ModArmorSlot.Head, 0);
					expect(re70 && reAfter70 == 70 && reState70 == 0 && reentrantHealCalls == 1, "K05 one-shot handler unsubscribed: after healing, SetArmorHealth(70) raises 2->0 without re-entering handler (still called once), health 70");
					expect(reZero && !ModArmorApi.HasArmor(zRe, ModArmorSlot.Head) && ModArmorApi.GetArmorHealth(zRe, ModArmorSlot.Head) == -1 && reentrantHealCalls == 1 && probe.Broken.Count == 1 && probe.Broken[0].Reason == ModArmorRemoveReason.Depleted && probe.State.Count == 2 && probe.State[0].NewState == 0 && probe.State[1].NewState == 2, "K06 without handler, second SetArmorHealth(0) follows normal path: StateChanged then Broken(Depleted), slot cleared; handler not re-invoked");
				}
			}
			catch (Exception ex)
			{
				failed++;
				failDetail = (failDetail == null ? string.Empty : failDetail + ", ") + "exception: " + ex.GetType().Name + ": " + ex.Message;
			}
			finally
			{
				probe.Detach();
				ModArmorEvents.RemoveHandlersFromAssembly(typeof(ModArmorSelfTest).Assembly);
				UnregisterAll(ids);
			}

			theReport.AppendLine("MOD 防具 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (failDetail != null ? " [" + failDetail + "]" : "（注册注销 / 双槽与替换 / 改血升降档与耗尽 / 伤害分池 Hand·bit0·bit4 / Killed清池 / Reset池复用 / 事件隔离 / 孤儿与重注册 / 存档v3·v2 / 同Id热替换 / 归零重入治疗）") + (resetNote.Length > 0 ? " {" + resetNote + "}" : string.Empty));
			return failed == 0;
		}

		/// <summary>
		/// 生成一个动态程序集（与主程序集不同），其中 public 静态方法 OnEquipped/OnBroken 只做自身静态计数器自增。
		/// 这样 RemoveHandlersFromAssembly 可按处理器 Method.Module.Assembly 精确识别并卸载这些订阅者；
		/// 方法签名只引用公开的事件参数类型，不访问自检类的私有成员。
		/// </summary>
		private static Type EmitHandlerProxy(string theAssemblyName, string theTypeName)
		{
			AssemblyName name = new AssemblyName(theAssemblyName + ".ArmorSelfTestProxy");
			AssemblyBuilder ab = AssemblyBuilder.DefineDynamicAssembly(name, AssemblyBuilderAccess.Run);
			ModuleBuilder mb = ab.DefineDynamicModule(name.Name + ".dll");
			TypeBuilder tb = mb.DefineType(theTypeName, TypeAttributes.Public | TypeAttributes.Class);
			FieldBuilder fe = tb.DefineField("EquippedHits", typeof(int), FieldAttributes.Public | FieldAttributes.Static);
			FieldBuilder fb = tb.DefineField("BrokenHits", typeof(int), FieldAttributes.Public | FieldAttributes.Static);
			MethodBuilder me = tb.DefineMethod("OnEquipped", MethodAttributes.Public | MethodAttributes.Static, typeof(void), new Type[] { typeof(ModArmorEventArgs) });
			ILGenerator ile = me.GetILGenerator();
			ile.Emit(OpCodes.Ldsfld, fe);
			ile.Emit(OpCodes.Ldc_I4_1);
			ile.Emit(OpCodes.Add);
			ile.Emit(OpCodes.Stsfld, fe);
			ile.Emit(OpCodes.Ret);
			MethodBuilder mbr = tb.DefineMethod("OnBroken", MethodAttributes.Public | MethodAttributes.Static, typeof(void), new Type[] { typeof(ModArmorBrokenEventArgs) });
			ILGenerator ilb = mbr.GetILGenerator();
			ilb.Emit(OpCodes.Ldsfld, fb);
			ilb.Emit(OpCodes.Ldc_I4_1);
			ilb.Emit(OpCodes.Add);
			ilb.Emit(OpCodes.Stsfld, fb);
			ilb.Emit(OpCodes.Ret);
			return tb.CreateType();
		}
	}
}
