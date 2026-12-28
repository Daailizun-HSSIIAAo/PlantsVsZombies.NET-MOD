using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using Lawn;
using Sexy;

namespace Lawn.Modding
{
	internal static class ModPlantFormSelfTest
	{
		private sealed class CountingBehaviour : ModPlantBehaviour
		{
			public int Entered, Exited, Clicked, Initialized;
			public override void OnInitialize(ModPlantContext theCtx) { this.Initialized++; }
			public override void OnFormEnter(ModPlantContext theCtx, int theOldForm, int theNewForm) { this.Entered++; }
			public override void OnFormExit(ModPlantContext theCtx, int theLeavingForm, int theNextForm) { this.Exited++; }
			public override void OnClick(ModPlantContext theCtx) { this.Clicked++; }
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> errors = new List<string>();
			Action<string, bool> check = delegate(string name, bool ok)
			{
				if (ok) passed++;
				else { failed++; errors.Add(name); }
			};
			FieldInfo tintField = typeof(ModContentRegistry).GetField("sFormTintEnabled", BindingFlags.NonPublic | BindingFlags.Static);
			object oldTint = tintField != null ? tintField.GetValue(null) : null;
			try
			{
				if (tintField != null) tintField.SetValue(null, false);
				check("exactly three official triggers", ModPlantFormSwitch.OfficialTriggers.Length == 3 && ModPlantFormSwitch.IsOfficialTrigger(ModPlantFormSwitch.TriggerPlantLongPress) && ModPlantFormSwitch.IsOfficialTrigger(ModPlantFormSwitch.TriggerClick) && ModPlantFormSwitch.IsOfficialTrigger(ModPlantFormSwitch.TriggerLoadoutLongPress) && ModPlantFormSwitch.IsOfficialTrigger(ModPlantFormSwitch.TriggerSeedBankLongPress) && !ModPlantFormSwitch.IsOfficialTrigger("mymod.health_auto"));
				const int testSeed = 190001;
				CountingBehaviour b0 = new CountingBehaviour(), b1 = new CountingBehaviour(), b2 = new CountingBehaviour();
				ModPlantFormDefinition[] forms = new ModPlantFormDefinition[]
				{
					new ModPlantFormDefinition { Name = "芽", Behaviour = b0, AttackInterval = 100 },
					new ModPlantFormDefinition { Name = "霜", Behaviour = b1, AttackInterval = 100 },
					new ModPlantFormDefinition { Name = "焰", Behaviour = b2, AttackInterval = 100 }
				};
				using (ModContext.Activate(new ModOwner("forms_selftest", "FormsSelfTest", typeof(ModPlantFormSelfTest).Assembly)))
				{
					ModContentRegistry.RegisterPlantForms(testSeed, forms);
				}
				check("loadout cycle & names", ModContentRegistry.HasMultiplePlantFormsForSeed(testSeed) && ModContentRegistry.CycleLoadoutEntryForm(testSeed, 0) == 1 && ModContentRegistry.CycleLoadoutEntryForm(testSeed, 1) == 2 && ModContentRegistry.CycleLoadoutEntryForm(testSeed, 2) == 0 && ModContentRegistry.GetPlantFormName(testSeed, 1) == "霜");
				Plant p = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
				Board board = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
				p.mSeedType = (SeedType)testSeed;
				p.mBoard = board;
				p.mModEntryFormIndex = 1;
				p.mModFormIndex = 0;
				p.mPlantMaxHealth = 300;
				p.mPlantHealth = 300;
				ModContentRegistry.InitPlant(p);
				check("entry form consumed only at initialize", p.mModFormIndex == 1 && p.mModEntryFormIndex == -1 && b1.Initialized == 1 && b0.Initialized == 0);
				ModPlantFormSwitchOutcome thirdParty = ModPlantFormSwitch.RequestSwitch(p, 2, "mymod.health_auto");
				check("third-party custom trigger switches through unified request, no OnClick", thirdParty == ModPlantFormSwitchOutcome.Success && p.mModFormIndex == 2 && b1.Exited == 1 && b2.Entered == 1 && b2.Clicked == 0);
				check("same/invalid targets rejected", ModPlantFormSwitch.RequestSwitch(p, 2, "mymod.health_auto") == ModPlantFormSwitchOutcome.SameForm && ModPlantFormSwitch.RequestSwitch(p, 99, "mymod.health_auto") == ModPlantFormSwitchOutcome.InvalidTargetIndex);
				// 官方植物切换改为长按：短按不切换，按住达到 LongPressTicks 才循环并调用 OnClick。
				FieldInfo pointerDownField = typeof(Plant).GetField("mModFormPointerDown", BindingFlags.NonPublic | BindingFlags.Instance);
				FieldInfo holdTicksField = typeof(Plant).GetField("mModFormPointerHoldTicks", BindingFlags.NonPublic | BindingFlags.Instance);
				FieldInfo longFiredField = typeof(Plant).GetField("mModFormLongFired", BindingFlags.NonPublic | BindingFlags.Instance);
				p.mModFormIndex = 2;
				pointerDownField.SetValue(p, true); holdTicksField.SetValue(p, 0); longFiredField.SetValue(p, false);
				for (int i = 0; i < ModPlantFormSwitch.LongPressTicks - 1; i++) p.AdvanceModFormLongPress(true);
				bool beforeThreshold = p.mModFormIndex == 2 && b0.Clicked == 0;
				p.AdvanceModFormLongPress(false); // 短按松手
				bool shortReleased = p.mModFormIndex == 2 && !(bool)pointerDownField.GetValue(p);
				pointerDownField.SetValue(p, true); holdTicksField.SetValue(p, 0); longFiredField.SetValue(p, false);
				for (int i = 0; i < ModPlantFormSwitch.LongPressTicks; i++) p.AdvanceModFormLongPress(true);
				check("official plant long press cycles & OnClick; short press does not switch", beforeThreshold && shortReleased && p.mModFormIndex == 0 && b2.Exited == 1 && b0.Entered == 1 && b0.Clicked == 1);
				SeedPacket sp = (SeedPacket)FormatterServices.GetUninitializedObject(typeof(SeedPacket));
				sp.mPacketType = (SeedType)testSeed;
				sp.mIndex = 3;
				sp.mModEntryFormIndex = 0;
				sp.HandleModBankLongPress();
				bool bank1 = sp.mModEntryFormIndex == 1;
				sp.HandleModBankLongPress();
				check("in-level card-slot long press cycles only packet entry form, planted untouched", bank1 && sp.mModEntryFormIndex == 2 && p.mModFormIndex == 0 && b2.Clicked == 0 && b2.Entered == 1);
				// 选卡变体序列化：带变体扩展读写往返 / 旧 GamePacket 无变体模式仍读为0
				sp.mModEntryFormIndex = 2;
				Sexy.Buffer buf = new Sexy.Buffer();
				sp.SaveToFile(buf, true);
				buf.SeekFront();
				SeedPacket sp2 = (SeedPacket)FormatterServices.GetUninitializedObject(typeof(SeedPacket));
				sp2.LoadFromFile(buf, true);
				check("SeedPacket entry form trailer roundtrip", sp2.mModEntryFormIndex == 2 && sp2.mPacketType == (SeedType)testSeed);
				Sexy.Buffer legacy = new Sexy.Buffer();
				sp.SaveToFile(legacy, false);
				legacy.SeekFront();
				SeedPacket sp3 = (SeedPacket)FormatterServices.GetUninitializedObject(typeof(SeedPacket));
				sp3.mModEntryFormIndex = 9;
				sp3.LoadFromFile(legacy, false);
				check("legacy SeedPacket packet without variant loads default", sp3.mModEntryFormIndex == 0 && sp3.mPacketType == (SeedType)testSeed);
				// ---------- 通用 FormPool：主形态 → 次形态 → 点击分支形态 ----------
				const int poolSeed = 190002;
				ModPlantFormDefinition[] poolForms = new ModPlantFormDefinition[18];
				string[] poolNames = new string[] { "主1", "主2", "次11", "次12", "次21", "次22", "分11A", "分11B", "分11C", "分12A", "分12B", "分12C", "分21A", "分21B", "分21C", "分22A", "分22B", "分22C" };
				for (int i = 0; i < poolForms.Length; i++) poolForms[i] = new ModPlantFormDefinition { Name = poolNames[i] };
				using (ModContext.Activate(new ModOwner("forms_selftest", "FormsSelfTest", typeof(ModPlantFormSelfTest).Assembly)))
				{
					ModContentRegistry.RegisterPlantForms(poolSeed, poolForms);
					ModPlantFormPoolDefinition pool = new ModPlantFormPoolDefinition();
					pool.LoadoutForms = new int[] { 1, 0 }; // 顺序 主2→主1，用于验证显示序号按池内顺序而非注册索引
					pool.SeedBankChildren[0] = new int[] { 2, 3 };
					pool.SeedBankChildren[1] = new int[] { 4, 5 };
					pool.ClickGroups = new int[][]
					{
						new int[] { 2, 6, 7, 8 }, new int[] { 3, 9, 10, 11 },
						new int[] { 4, 12, 13, 14 }, new int[] { 5, 15, 16, 17 }
					};
					ModContentRegistry.RegisterPlantFormPool(poolSeed, pool);
				}
				check("FormPool loadout only cycles primary forms", ModContentRegistry.GetPlantFormName(poolSeed, 0) == "主1" && ModContentRegistry.CycleLoadoutEntryForm(poolSeed, 0) == 1 && ModContentRegistry.CycleLoadoutEntryForm(poolSeed, 1) == 0 && ModContentRegistry.GetLoadoutDisplayNumber(poolSeed, 1) == 1 && ModContentRegistry.GetLoadoutDisplayNumber(poolSeed, 0) == 2);
				check("FormPool seedbank maps primary to its own children pool", ModContentRegistry.GetEffectiveSeedBankEntryForm(poolSeed, 0) == 2 && ModContentRegistry.GetEffectiveSeedBankEntryForm(poolSeed, 1) == 4 && ModContentRegistry.CycleSeedBankEntryForm(poolSeed, 0) == 3 && ModContentRegistry.CycleSeedBankEntryForm(poolSeed, 3) == 2 && ModContentRegistry.CycleSeedBankEntryForm(poolSeed, 1) == 5 && ModContentRegistry.CycleSeedBankEntryForm(poolSeed, 5) == 4 && ModContentRegistry.GetSeedBankDisplayNumber(poolSeed, 0) == 1 && ModContentRegistry.GetSeedBankDisplayNumber(poolSeed, 3) == 2 && ModContentRegistry.GetSeedBankDisplayNumber(poolSeed, 1) == 1 && ModContentRegistry.GetSeedBankDisplayNumber(poolSeed, 5) == 2);
				check("FormPool root inference for repick", ModContentRegistry.GetLoadoutRootForm(poolSeed, 2) == 0 && ModContentRegistry.GetLoadoutRootForm(poolSeed, 3) == 0 && ModContentRegistry.GetLoadoutRootForm(poolSeed, 4) == 1 && ModContentRegistry.GetLoadoutRootForm(poolSeed, 5) == 1);
				check("FormPool click cycles branch group per secondary", ModContentRegistry.GetClickNextFormIndex(poolSeed, 2) == 6 && ModContentRegistry.GetClickNextFormIndex(poolSeed, 6) == 7 && ModContentRegistry.GetClickNextFormIndex(poolSeed, 8) == 2 && ModContentRegistry.GetClickNextFormIndex(poolSeed, 5) == 15 && ModContentRegistry.GetClickNextFormIndex(poolSeed, 17) == 5 && ModContentRegistry.GetClickNextFormIndex(poolSeed, 0) == 0);
				SeedPacket poolPacket = (SeedPacket)FormatterServices.GetUninitializedObject(typeof(SeedPacket));
				poolPacket.mPacketType = (SeedType)poolSeed;
				poolPacket.mModEntryFormIndex = 0;
				bool effPrimary = poolPacket.GetModPlantingEntryForm() == 2;
				poolPacket.HandleModBankLongPress();
				bool bankChild = poolPacket.mModEntryFormIndex == 3 && poolPacket.GetModPlantingEntryForm() == 3;
				poolPacket.HandleModBankLongPress();
				bool bankBack = poolPacket.mModEntryFormIndex == 2;
				poolPacket.mModEntryFormIndex = 1;
				bool effOther = poolPacket.GetModPlantingEntryForm() == 4;
				poolPacket.HandleModBankLongPress();
				bool otherChild = poolPacket.mModEntryFormIndex == 5 && poolPacket.GetModPlantingEntryForm() == 5;
				check("FormPool in-level slot keeps primary group while cycling children", effPrimary && bankChild && bankBack && effOther && otherChild);
				Plant poolPlant = (Plant)FormatterServices.GetUninitializedObject(typeof(Plant));
				poolPlant.mSeedType = (SeedType)poolSeed;
				poolPlant.mBoard = board;
				poolPlant.mModEntryFormIndex = poolPacket.GetModPlantingEntryForm();
				poolPlant.mModFormIndex = 0;
				poolPlant.mPlantMaxHealth = 300;
				poolPlant.mPlantHealth = 300;
				ModContentRegistry.InitPlant(poolPlant);
				ModContentRegistry.HandlePlantLongPress(poolPlant);
				bool clickedBranch = poolPlant.mModFormIndex == 15; // 选卡主2（索引 1）→ 卡槽当前形态次22（索引 5）→ 长按进入点击分支分22A（索引 15）
				// 特定植物特定形态的卡槽背景：上下文暴露有效/配置形态，FormIndex/FormIndices 可精确筛选。
				ModSeedPacketContext formCtx0 = ModSeedPacketStyleRegistry.CreateContext((SeedType)poolSeed, (SeedType)poolSeed, SeedType.SEED_NONE, 0f, 255, true, true, 0);
				ModSeedPacketContext formCtx1 = ModSeedPacketStyleRegistry.CreateContext((SeedType)poolSeed, (SeedType)poolSeed, SeedType.SEED_NONE, 0f, 255, true, true, 1);
				ModSeedPacketStyle formStyle = null;
				bool formStyleMatched = false, formStyleOtherUnmatched = false;
				using (ModContext.Activate(new ModOwner("forms_selftest", "FormsSelfTest", typeof(ModPlantFormSelfTest).Assembly)))
				{
					formStyle = ModSeedPacketStyleRegistry.Register(new ModSeedPacketStyle
					{
						Id = "form_background", Priority = 100,
						SeedTypes = new int[] { poolSeed }, FormIndex = 2, FormIndices = new int[] { 2 },
						Draw = delegate(ModSeedPacketCanvas c, ModSeedPacketContext x) { }
					});
				}
				try
				{
					formStyleMatched = ModSeedPacketStyleRegistry.ResolveStyle(formCtx0) == formStyle;
					formStyleOtherUnmatched = ModSeedPacketStyleRegistry.ResolveStyle(formCtx1) != formStyle;
				}
				finally
				{
					using (ModContext.Activate(new ModOwner("forms_selftest", "FormsSelfTest", typeof(ModPlantFormSelfTest).Assembly)))
						ModSeedPacketStyleRegistry.Unregister("form_background");
				}
				check("seed packet form-specific background context & style filter", formCtx0.HasMultipleForms && formCtx0.ConfiguredFormIndex == 0 && formCtx0.FormIndex == 2 && formCtx1.ConfiguredFormIndex == 1 && formCtx1.FormIndex == 4 && !string.IsNullOrEmpty(formCtx0.FormId) && formCtx0.FormName == "次11" && formStyleMatched && formStyleOtherUnmatched);
				using (ModContext.Activate(new ModOwner("forms_selftest", "FormsSelfTest", typeof(ModPlantFormSelfTest).Assembly)))
				{
					ModContentRegistry.ClearPlantFormPool(poolSeed);
				}
				check("FormPool clear restores legacy flat cycle", ModContentRegistry.GetPlantFormPool(poolSeed) == null && ModContentRegistry.CycleLoadoutEntryForm(poolSeed, 0) == 1 && ModContentRegistry.CycleSeedBankEntryForm(poolSeed, 0) == 1 && ModContentRegistry.GetClickNextFormIndex(poolSeed, 6) == 7);
			}
			catch (Exception ex)
			{
				failed++; errors.Add("exception: " + ex.ToString());
			}
			finally
			{
				if (tintField != null) tintField.SetValue(null, oldTint);
			}
			bool ok = failed == 0;
			theReport.AppendLine("多形态切换体系自检: " + (ok ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (ok ? "（三种官方触发器/选卡循环/入场形态初始化/第三方统一切换/OnClick区分/变体序列化）" : " [" + string.Join("; ", errors.ToArray()) + "]"));
			return ok;
		}
	}
}
