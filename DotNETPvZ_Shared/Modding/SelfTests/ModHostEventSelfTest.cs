// ============================================================================
// 宿主通用事件自检（--mod-verify 调用）：
//   ModSaveEvents（Board 存档/读档）与 ModProfileEvents（玩家档案生命周期）的
//   事件派发、参数填充、Owner 自动退订与 Assembly 清理。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;

namespace Lawn.Modding
{
	internal static class ModHostEventSelfTest
	{
		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			List<string> errors = new List<string>();
			Action<string, bool> check = delegate(string name, bool cond)
			{
				if (cond) passed++;
				else { failed++; errors.Add(name); }
			};
			try
			{
				// ---------- 1) Board 存档/读档事件 ----------
				Assembly selfAssembly = typeof(ModHostEventSelfTest).Assembly;
				Board board = (Board)FormatterServices.GetUninitializedObject(typeof(Board));
				board.mLevel = 42;
				object buffer = new object();
				List<ModBoardSaveEventArgs> boardArgs = new List<ModBoardSaveEventArgs>();
				List<string> boardOrder = new List<string>();
				EventHandler<ModBoardSaveEventArgs> onSaving = delegate(object s, ModBoardSaveEventArgs e) { boardOrder.Add("saving"); boardArgs.Add(e); };
				EventHandler<ModBoardSaveEventArgs> onSaved = delegate(object s, ModBoardSaveEventArgs e) { boardOrder.Add("saved"); boardArgs.Add(e); };
				EventHandler<ModBoardSaveEventArgs> onLoading = delegate(object s, ModBoardSaveEventArgs e) { boardOrder.Add("loading"); boardArgs.Add(e); };
				EventHandler<ModBoardSaveEventArgs> onLoaded = delegate(object s, ModBoardSaveEventArgs e) { boardOrder.Add("loaded"); boardArgs.Add(e); };
				const string saveOwner = "host_evt_save_test";
				using (ModContext.Activate(new ModOwner(saveOwner, "Save Test", selfAssembly)))
				{
					ModSaveEvents.BoardSaving += onSaving;
					ModSaveEvents.BoardSaved += onSaved;
					ModSaveEvents.BoardLoading += onLoading;
					ModSaveEvents.BoardLoaded += onLoaded;
				}
				ModSaveEvents.RaiseBoardSaving(board, buffer);
				ModSaveEvents.RaiseBoardSaved(board, buffer, false);
				ModSaveEvents.RaiseBoardLoading(board, buffer);
				ModSaveEvents.RaiseBoardLoaded(board, buffer);
				check("save event order", boardOrder.Count == 4 && boardOrder[0] == "saving" && boardOrder[1] == "saved" && boardOrder[2] == "loading" && boardOrder[3] == "loaded");
				check("save event args populated", boardArgs.Count == 4 && object.ReferenceEquals(boardArgs[0].Board, board) && boardArgs[0].Level == 42 && object.ReferenceEquals(boardArgs[0].Buffer, buffer) && boardArgs[0].Success && !boardArgs[1].Success && boardArgs[3].Success);
				int removedSave = ModSaveEvents.RemoveHandlersByOwner(saveOwner);
				check("save events owner cleanup", removedSave == 4);
				ModSaveEvents.RaiseBoardLoaded(board, buffer);
				check("save events removed owner not called", boardOrder.Count == 4);

				// ---------- 2) Profile 生命周期事件 ----------
				PlayerInfo profileA = (PlayerInfo)FormatterServices.GetUninitializedObject(typeof(PlayerInfo));
				profileA.mId = 7U; profileA.mName = "Alpha";
				PlayerInfo profileB = (PlayerInfo)FormatterServices.GetUninitializedObject(typeof(PlayerInfo));
				profileB.mId = 8U; profileB.mName = "Beta";
				List<ModProfileEventArgs> profileArgs = new List<ModProfileEventArgs>();
				List<string> profileOrder = new List<string>();
				EventHandler<ModProfileEventArgs> onMgrLoaded = delegate(object s, ModProfileEventArgs e) { profileOrder.Add("managerLoaded"); profileArgs.Add(e); };
				EventHandler<ModProfileEventArgs> onMgrSaved = delegate(object s, ModProfileEventArgs e) { profileOrder.Add("managerSaved"); profileArgs.Add(e); };
				EventHandler<ModProfileEventArgs> onProfileLoaded = delegate(object s, ModProfileEventArgs e) { profileOrder.Add("profileLoaded"); profileArgs.Add(e); };
				EventHandler<ModProfileEventArgs> onProfileSaved = delegate(object s, ModProfileEventArgs e) { profileOrder.Add("profileSaved"); profileArgs.Add(e); };
				EventHandler<ModProfileEventArgs> onCreated = delegate(object s, ModProfileEventArgs e) { profileOrder.Add("created"); profileArgs.Add(e); };
				EventHandler<ModProfileEventArgs> onDeleting = delegate(object s, ModProfileEventArgs e) { profileOrder.Add("deleting"); profileArgs.Add(e); };
				EventHandler<ModProfileEventArgs> onDeleted = delegate(object s, ModProfileEventArgs e) { profileOrder.Add("deleted"); profileArgs.Add(e); };
				EventHandler<ModProfileEventArgs> onRemoved = delegate(object s, ModProfileEventArgs e) { profileOrder.Add("removed"); profileArgs.Add(e); };
				EventHandler<ModProfileEventArgs> onRenamed = delegate(object s, ModProfileEventArgs e) { profileOrder.Add("renamed"); profileArgs.Add(e); };
				EventHandler<ModProfileEventArgs> onActive = delegate(object s, ModProfileEventArgs e) { profileOrder.Add("active"); profileArgs.Add(e); };
				const string profileOwner = "host_evt_profile_test";
				using (ModContext.Activate(new ModOwner(profileOwner, "Profile Test", selfAssembly)))
				{
					ModProfileEvents.ProfileManagerLoaded += onMgrLoaded;
					ModProfileEvents.ProfileManagerSaved += onMgrSaved;
					ModProfileEvents.ProfileLoaded += onProfileLoaded;
					ModProfileEvents.ProfileSaved += onProfileSaved;
					ModProfileEvents.ProfileCreated += onCreated;
					ModProfileEvents.ProfileDeleting += onDeleting;
					ModProfileEvents.ProfileDeleted += onDeleted;
					ModProfileEvents.ProfileRemoved += onRemoved;
					ModProfileEvents.ProfileRenamed += onRenamed;
					ModProfileEvents.ActiveProfileChanged += onActive;
				}
				ModProfileEvents.RaiseProfileManagerLoaded(true, 2);
				ModProfileEvents.RaiseProfileManagerSaved(false, 2);
				ModProfileEvents.RaiseProfileLoaded(profileA, true);
				ModProfileEvents.RaiseProfileSaved(profileA, false);
				ModProfileEvents.RaiseProfileCreated(profileB, 3);
				ModProfileEvents.RaiseProfileDeleting(profileA);
				ModProfileEvents.RaiseProfileDeleted(profileA, true);
				ModProfileEvents.RaiseProfileRemoved(profileB, true, 1);
				ModProfileEvents.RaiseProfileRenamed(profileA, "Alpha", "Gamma", 1);
				ModProfileEvents.RaiseActiveProfileChanged(profileA, profileB);
				ModProfileEvents.RaiseActiveProfileChanged(profileA, profileA);
				ModProfileEvents.RaiseActiveProfileChanged(profileA, profileA, "OldAlpha");
				check("profile event order", profileOrder.Count == 11 && profileOrder[0] == "managerLoaded" && profileOrder[9] == "active" && profileOrder[10] == "active");
				check("manager event args", profileArgs[0].Success && profileArgs[0].ProfileCount == 2 && profileArgs[0].Profile == null && !profileArgs[1].Success && profileArgs[1].ProfileCount == 2);
				check("profile load/save args", object.ReferenceEquals(profileArgs[2].Profile, profileA) && profileArgs[2].PlayerId == "7" && profileArgs[2].Name == "Alpha" && profileArgs[2].Success && !profileArgs[3].Success);
				check("created/deleting/deleted args", object.ReferenceEquals(profileArgs[4].Profile, profileB) && profileArgs[4].ProfileCount == 3 && profileArgs[4].PlayerId == "8" && profileArgs[5].PlayerId == "7" && profileArgs[6].Success);
				check("removed/renamed args", profileArgs[7].ProfileCount == 1 && profileArgs[7].Success && profileArgs[8].OldName == "Alpha" && profileArgs[8].NewName == "Gamma" && profileArgs[8].Name == "Alpha");
				ModProfileEventArgs active = profileArgs[9];
				check("active profile change args", object.ReferenceEquals(active.OldProfile, profileA) && object.ReferenceEquals(active.Profile, profileB) && active.OldPlayerId == "7" && active.PlayerId == "8" && active.OldName == "Alpha" && active.Name == "Beta" && active.NewName == "Beta");
				ModProfileEventArgs activeOldName = profileArgs[10];
				check("active profile explicit old name", activeOldName.OldName == "OldAlpha" && activeOldName.NewName == "Alpha");
				int removedProfile = ModProfileEvents.RemoveHandlersByOwner(profileOwner);
				check("profile events owner cleanup", removedProfile == 10);
				ModProfileEvents.RaiseProfileDeleted(profileA, true);
				check("profile events removed owner not called", profileOrder.Count == 11);

				// ---------- 3) 程序集级清理 ----------
				using (ModContext.Activate(new ModOwner("host_evt_asm_test", "Assembly Test", selfAssembly)))
				{
					ModSaveEvents.BoardSaved += delegate(object s, ModBoardSaveEventArgs e) { boardOrder.Add("asm"); };
					ModProfileEvents.ProfileSaved += delegate(object s, ModProfileEventArgs e) { profileOrder.Add("asm"); };
				}
				ModSaveEvents.RaiseBoardSaved(board, buffer, true);
				ModProfileEvents.RaiseProfileSaved(profileA, true);
				bool asmHandlersRan = boardOrder.Count == 5 && profileOrder.Count == 12;
				ModSaveEvents.RemoveHandlersFromAssembly(selfAssembly);
				ModProfileEvents.RemoveHandlersFromAssembly(selfAssembly);
				ModSaveEvents.RaiseBoardSaved(board, buffer, true);
				ModProfileEvents.RaiseProfileSaved(profileA, true);
				check("assembly cleanup removes save/profile handlers", asmHandlersRan && boardOrder.Count == 5 && profileOrder.Count == 12);
			}
			catch (Exception ex)
			{
				failed++;
				errors.Add("exception: " + ex.Message + "\n" + ex.StackTrace);
			}
			bool ok = failed == 0;
			theReport.AppendLine("宿主 Board/Profile 事件自检: " + (ok ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (ok ? "（Board 存档/读档顺序与参数/Profile 生命周期/Owner/Assembly 清理）" : " [" + string.Join("; ", errors.ToArray()) + "]"));
			return ok;
		}
	}
}
