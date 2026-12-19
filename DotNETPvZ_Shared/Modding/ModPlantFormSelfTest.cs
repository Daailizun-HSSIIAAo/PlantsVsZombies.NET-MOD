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
				check("exactly three official triggers", ModPlantFormSwitch.OfficialTriggers.Length == 3 && ModPlantFormSwitch.IsOfficialTrigger(ModPlantFormSwitch.TriggerClick) && ModPlantFormSwitch.IsOfficialTrigger(ModPlantFormSwitch.TriggerLoadoutLongPress) && ModPlantFormSwitch.IsOfficialTrigger(ModPlantFormSwitch.TriggerSeedBankLongPress) && !ModPlantFormSwitch.IsOfficialTrigger("mymod.health_auto"));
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
				bool clickConsumed = ModContentRegistry.HandlePlantClick(p);
				check("official click cycles & OnClick", clickConsumed && p.mModFormIndex == 0 && b2.Exited == 1 && b0.Entered == 1 && b0.Clicked == 1);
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
