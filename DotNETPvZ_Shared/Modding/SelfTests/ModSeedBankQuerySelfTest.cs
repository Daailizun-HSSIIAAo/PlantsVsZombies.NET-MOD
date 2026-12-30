using System;
using System.Runtime.Serialization;
using System.Text;
using Lawn;

namespace Lawn.Modding
{
	/// <summary>卡槽只读查询 API：槽位/分页/冷却/选中/可用状态/形态/自定义内容 Id 与快捷查找回归。</summary>
	internal static class ModSeedBankQuerySelfTest
	{
		private static SeedPacket Packet(int index, SeedType type, SeedType imitater = SeedType.SEED_NONE)
		{
			SeedPacket p = (SeedPacket)FormatterServices.GetUninitializedObject(typeof(SeedPacket));
			p.mIndex = index; p.mPacketType = type; p.mImitaterType = imitater;
			p.mActive = true; p.mRefreshing = false; p.mRefreshCounter = 0; p.mRefreshTime = 0;
			p.mTimesUsed = 0; p.mOffsetY = 0; p.mModEntryFormIndex = 0;
			return p;
		}

		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0; string fail = null;
			Action<bool, string> expect = (ok, name) => { if (ok) passed++; else { failed++; fail = (fail == null ? string.Empty : fail + ", ") + name; } };
			const string owner = "seedbank_query_selftest";
			try
			{
				Board board = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
				SeedBank bank = (SeedBank)FormatterServices.GetUninitializedObject(typeof(SeedBank));
				bank.mBoard = board;
				bank.mSeedPackets = new SeedPacket[12];
				bank.mNumPackets = 11; bank.mModPageIndex = 1; bank.mModPageCount = 3; bank.mModPageSize = 4;
				for (int i = 0; i < bank.mSeedPackets.Length; i++) bank.mSeedPackets[i] = Packet(i, SeedType.SEED_NONE);
				board.mSeedBank = bank;
				board.mCursorObject = (CursorObject)FormatterServices.GetUninitializedObject(typeof(CursorObject));
				board.mCursorObject.mCursorType = CursorType.CURSOR_TYPE_PLANT_FROM_BANK; board.mCursorObject.mSeedBankIndex = 3;
				bank.mSeedPackets[0] = Packet(0, SeedType.SEED_SUNFLOWER); bank.mSeedPackets[0].mTimesUsed = 2;
				bank.mSeedPackets[1] = Packet(1, SeedType.SEED_IMITATER, SeedType.SEED_WALLNUT);
				bank.mSeedPackets[2] = Packet(2, SeedType.SEED_NONE); bank.mSeedPackets[2].mActive = false;
				// 选中卡：原版拿卡时会暂时 mActive=false，但并非冷却。
				bank.mSeedPackets[3] = Packet(3, SeedType.SEED_WALLNUT); bank.mSeedPackets[3].mActive = false;
				// 正常冷却卡：mRefreshing=true，剩余 200-30=170 tick。
				bank.mSeedPackets[4] = Packet(4, SeedType.SEED_PEASHOOTER); bank.mSeedPackets[4].mActive = false; bank.mSeedPackets[4].mRefreshing = true; bank.mSeedPackets[4].mRefreshCounter = 30; bank.mSeedPackets[4].mRefreshTime = 200;
				bank.mSeedPackets[5] = Packet(5, SeedType.SEED_SUNFLOWER);
				bank.mSeedPackets[6] = Packet(6, SeedType.SEED_NONE); bank.mSeedPackets[6].mActive = false;
				bank.mSeedPackets[7] = Packet(7, SeedType.SEED_WALLNUT);
				bank.mSeedPackets[8] = Packet(8, SeedType.SEED_SNOWPEA);
				bank.mSeedPackets[9] = Packet(9, SeedType.SEED_TALLNUT);
				bank.mSeedPackets[10] = Packet(10, SeedType.SEED_CABBAGEPULT); bank.mSeedPackets[10].mModEntryFormIndex = 1;

				ModSeedBankInfo info = ModSeedBankApi.GetBank(board);
				expect(info.IsValid && info.SlotCount == 11 && info.Capacity == 12, "bank counts");
				expect(info.PageIndex == 1 && info.PageCount == 3 && info.PageSize == 4 && info.PageStartIndex == 4 && info.PageEndIndex == 8 && info.HasPreviousPage && info.HasNextPage, "bank paging");
				expect(info.SelectedSlotIndex == 3 && info.SelectedSlot == ModSeedBankApi.GetSlot(board, 3), "selected slot index and view");
				expect(info.Slots.Length == 11 && info.VisibleSlots.Length == 3, "bank slots vs visible slots");
				expect(ModSeedBankApi.GetSlotCount(board) == 11 && ModSeedBankApi.GetSlots(board, false).Length == 9, "slot count and nonempty filter");
				expect(ModSeedBankApi.TryGetSlot(board, 4, out ModCardSlotInfo cool) && cool.Index == 4 && cool.SeedType == (int)SeedType.SEED_PEASHOOTER && cool.IsCoolingDown && cool.IsRefreshing && !cool.IsReady && cool.CooldownTicksRemaining == 170 && cool.RefreshCounter == 30 && cool.RefreshTime == 200, "cooling slot details");
				ModCardSlotInfo selected = ModSeedBankApi.GetSlot(board, 3);
				expect(selected.SeedType == (int)SeedType.SEED_WALLNUT && selected.EffectiveSeedType == (int)SeedType.SEED_WALLNUT && !selected.IsActive && selected.IsSelected && !selected.IsCoolingDown && !selected.IsReady && selected.DisplayName == "SEED_WALLNUT", "selected held slot is not cooling");
				ModCardSlotInfo imit = ModSeedBankApi.GetSlot(board, 1);
				expect(imit.IsImitater && imit.SeedType == (int)SeedType.SEED_IMITATER && imit.ImitaterType == (int)SeedType.SEED_WALLNUT && imit.EffectiveSeedType == (int)SeedType.SEED_WALLNUT && imit.IsReady && imit.IsActive, "imitater effective seed");
				ModCardSlotInfo empty = ModSeedBankApi.GetSlot(board, 2);
				expect(empty.IsValid && empty.IsEmpty && empty.SeedType == -1 && empty.EffectiveSeedType == -1 && empty.ContentId == null && empty.DisplayName == null && !empty.IsReady && !empty.CanPickUp, "empty slot");
				ModCardSlotInfo edge = ModSeedBankApi.GetSlot(board, 7);
				expect(edge.IsOnCurrentPage && edge.IsVisible && !ModSeedBankApi.GetSlot(board, 3).IsOnCurrentPage && !ModSeedBankApi.GetSlot(board, 8).IsOnCurrentPage && ModSeedBankApi.GetVisibleSlots(board).Length == 3, "page visibility");
				expect(ModSeedBankApi.FindSlotIndex(board, (int)SeedType.SEED_WALLNUT) == 1 && ModSeedBankApi.FindSlotIndex(board, (int)SeedType.SEED_WALLNUT, false) == 3, "find slot raw vs imitater effective");
				expect(ModSeedBankApi.FindSlots(board, (int)SeedType.SEED_WALLNUT).Length == 3 && ModSeedBankApi.FindSlotIndex(board, (int)SeedType.SEED_GATLINGPEA) == -1, "find multiple and missing");
				expect(!ModSeedBankApi.TryGetSlot(board, 99, out ModCardSlotInfo bad) && !bad.IsValid && bad.Index == -1 && bad.IsEmpty, "out-of-range slot");

				int customSeed;
				using (ModContext.Activate(new ModOwner(owner, "SeedBankQuerySelfTest", typeof(ModSeedBankQuerySelfTest).Assembly)))
				{
					customSeed = ModContentRegistry.RegisterPlant(new ModPlantDefinition { Id = "card_slot_test", Name = "卡槽测试花", VisualSeedType = (int)SeedType.SEED_SUNFLOWER, MaxHealth = 300, AttackInterval = 0, ProjectileType = -1 });
				}
				ModPlantDefinition customDef = ModContentRegistry.GetPlantDefinition(customSeed);
				bank.mSeedPackets[8] = Packet(8, (SeedType)customSeed);
				ModCardSlotInfo custom = ModSeedBankApi.GetSlot(board, 8);
				expect(customDef != null && custom.ContentId == customDef.Id && custom.DisplayName == "卡槽测试花" && ModSeedBankApi.FindSlotIndex(board, customSeed) == 8 && ModSeedBankApi.FindSlotIndexByContentId(board, customDef.Id) == 8 && ModSeedBankApi.FindSlotByContentId(board, customDef.Id) == custom, "custom content id and name lookup");
				expect(ModSeedBankApi.FindSlotIndexByContentId(board, null) == -1 && ModSeedBankApi.FindSlotIndexByContentId(board, "not:present") == -1, "invalid content lookup");
				Board noBank = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
				ModSeedBankInfo invalid = ModSeedBankApi.GetBank(noBank); Board nullBoard = null; ModSeedBankInfo nullInfo = ModSeedBankApi.GetBank(nullBoard);
				expect(!invalid.IsValid && invalid.SlotCount == 0 && invalid.Slots.Length == 0 && invalid.PageStartIndex == -1 && invalid.SelectedSlotIndex == -1 && !nullInfo.IsValid && ModSeedBankApi.GetSlots(noBank).Length == 0 && ModSeedBankApi.FindSlotIndex(noBank, 0) == -1, "missing bank safe defaults");
				using (ModContext.Activate(new ModOwner(owner, "SeedBankQuerySelfTest", typeof(ModSeedBankQuerySelfTest).Assembly)))
				{
					if (customDef != null) ModContentRegistry.UnregisterPlant(customDef.Id);
					ModContentRegistry.UnregisterByOwner(owner);
				}
			}
			catch (Exception ex) { failed++; fail = "exception: " + ex; }
			theReport.AppendLine("卡槽只读查询 API 自检: " + (failed == 0 ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (fail == null ? "（槽位/容量/分页/冷却与剩余tick/选中持卡不误判冷却/空槽/模仿者有效种子/当前页可见/按种子与内容Id查找/自定义名称/无卡槽安全降级）" : " [failed: " + fail + "]"));
			return failed == 0;
		}
	}
}
