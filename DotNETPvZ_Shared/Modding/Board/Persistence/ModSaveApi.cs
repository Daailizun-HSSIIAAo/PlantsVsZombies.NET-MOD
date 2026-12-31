// ============================================================================
// MOD 自定义数据存档公开 API（ModSaveApi）。
// 写入/删除/清空：严格按调用方程序集 Owner 隔离；读取/枚举：全开放（可读任意 owner）。
// 数据形态：owner → key → string（推荐 JSON）。单值≤64KB，单 owner 单载体≤256KB，单存档 MOD 段≤1MB。
// 所有问题只记录日志并安全忽略，绝不抛出影响游戏主循环。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Lawn.Modding
{
	public static class ModSaveApi
	{
		private const string BoardCarrier = "board";
		private const string EntityCarrier = "entity";
		// 模拟服务（ModState/ModRng/ModScheduler）内部使用的保留键前缀；禁止 MOD 写入并从枚举中隐藏。
		private const string ReservedSimKeyPrefix = "$sim$";

		private static bool IsReservedSimKey(string theKey)
		{
			return !string.IsNullOrEmpty(theKey) && theKey.StartsWith(ReservedSimKeyPrefix, StringComparison.Ordinal);
		}

		private static string CurrentOwner(Assembly theCaller)
		{
			return ModContext.ResolveOwner(theCaller).Id;
		}

		private static void LogIgnored(string theOperation, string theReason)
		{
			ModSavePersistence.Log("ModSaveApi." + theOperation + " 忽略: " + theReason);
		}

		// ================= 写入/删除/清空：owner 隔离 =================
		public static void SetBoardData(object theBoard, string key, string value)
		{
			Board board = theBoard as Board;
			if (board == null) { LogIgnored("SetBoardData", "theBoard 不是有效 Board"); return; }
			string owner = CurrentOwner(Assembly.GetCallingAssembly());
			SetBoardDataCore(board, owner, key, value);
		}

		private static void SetBoardDataCore(Board theBoard, string theOwner, string theKey, string theValue)
		{
			string reason = null;
			if (!ModSavePersistence.IsValidOwner(theOwner, out reason) || !ModSavePersistence.IsValidKey(theKey, out reason))
			{
				LogIgnored("SetBoardData", "owner/key 非法: " + reason);
				return;
			}
			if (IsReservedSimKey(theKey))
			{
				LogIgnored("SetBoardData", "key 使用宿主保留前缀 " + ReservedSimKeyPrefix + "（请换用普通 key）");
				return;
			}
			if (theValue == null) { RemoveBoardDataCore(theBoard, theOwner, theKey); return; }
			if (theBoard.mModData == null) theBoard.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			if (!ModSavePersistence.TrySetValue(theBoard.mModData, theOwner, theKey, theValue, "board", out reason))
			{
				if (!string.IsNullOrEmpty(reason) && reason.Contains("超过")) { /* TrySetValue 已记录超限日志 */ }
				else LogIgnored("SetBoardData", reason ?? "写入失败");
			}
		}

		public static bool RemoveBoardData(object theBoard, string key)
		{
			Board board = theBoard as Board;
			if (board == null) { LogIgnored("RemoveBoardData", "theBoard 不是有效 Board"); return false; }
			return RemoveBoardDataCore(board, CurrentOwner(Assembly.GetCallingAssembly()), key);
		}

		private static bool RemoveBoardDataCore(Board theBoard, string theOwner, string theKey)
		{
			string reason = null;
			if (theBoard == null || !ModSavePersistence.IsValidOwner(theOwner, out reason) || !ModSavePersistence.IsValidKey(theKey, out reason))
			{
				LogIgnored("RemoveBoardData", "载体或 owner/key 非法: " + (reason ?? "invalid board"));
				return false;
			}
			if (IsReservedSimKey(theKey)) return false;
			Dictionary<string, string> ownerMap;
			if (theBoard.mModData == null || !theBoard.mModData.TryGetValue(theOwner, out ownerMap) || ownerMap == null) return false;
			bool removed = ownerMap.Remove(theKey);
			if (ownerMap.Count == 0) theBoard.mModData.Remove(theOwner);
			return removed;
		}

		public static void ClearOwnerBoardData(object theBoard)
		{
			Board board = theBoard as Board;
			if (board == null) { LogIgnored("ClearOwnerBoardData", "theBoard 不是有效 Board"); return; }
			string owner = CurrentOwner(Assembly.GetCallingAssembly());
			string reason = null;
			if (!ModSavePersistence.IsValidOwner(owner, out reason)) { LogIgnored("ClearOwnerBoardData", reason); return; }
			if (board.mModData != null) board.mModData.Remove(owner);
		}

		public static void SetEntityData(object theEntity, string key, string value)
		{
			bool valid; string desc;
			Dictionary<string, Dictionary<string, string>> store = ModSavePersistence.GetEntityStore(theEntity, true, out valid, out desc);
			if (!valid) { LogIgnored("SetEntityData", "theEntity 不是有效实体（GameObject/LawnMower/GridItem）"); return; }
			SetEntityDataCore(store, desc, CurrentOwner(Assembly.GetCallingAssembly()), key, value);
		}

		private static void SetEntityDataCore(Dictionary<string, Dictionary<string, string>> theStore, string theDescription, string theOwner, string theKey, string theValue)
		{
			string reason = null;
			if (!ModSavePersistence.IsValidOwner(theOwner, out reason) || !ModSavePersistence.IsValidKey(theKey, out reason))
			{
				LogIgnored("SetEntityData", "owner/key 非法: " + reason);
				return;
			}
			if (theStore == null) { LogIgnored("SetEntityData", "实体存储不可用"); return; }
			if (theValue == null) { RemoveEntityDataCore(theStore, theOwner, theKey); return; }
			if (!ModSavePersistence.TrySetValue(theStore, theOwner, theKey, theValue, theDescription, out reason))
			{
				if (string.IsNullOrEmpty(reason) || !reason.Contains("超过")) LogIgnored("SetEntityData", reason ?? "写入失败");
			}
		}

		public static bool RemoveEntityData(object theEntity, string key)
		{
			bool valid; string desc;
			Dictionary<string, Dictionary<string, string>> store = ModSavePersistence.GetEntityStore(theEntity, false, out valid, out desc);
			if (!valid) { LogIgnored("RemoveEntityData", "theEntity 不是有效实体（GameObject/LawnMower/GridItem）"); return false; }
			return RemoveEntityDataCore(store, CurrentOwner(Assembly.GetCallingAssembly()), key);
		}

		private static bool RemoveEntityDataCore(Dictionary<string, Dictionary<string, string>> theStore, string theOwner, string theKey)
		{
			string reason = null;
			if (!ModSavePersistence.IsValidOwner(theOwner, out reason) || !ModSavePersistence.IsValidKey(theKey, out reason))
			{
				LogIgnored("RemoveEntityData", "载体或 owner/key 非法: " + (reason ?? "invalid entity"));
				return false;
			}
			Dictionary<string, string> ownerMap;
			if (theStore == null || !theStore.TryGetValue(theOwner, out ownerMap) || ownerMap == null) return false;
			bool removed = ownerMap.Remove(theKey);
			if (ownerMap.Count == 0) theStore.Remove(theOwner);
			return removed;
		}

		public static void ClearOwnerEntityData(object theEntity)
		{
			bool valid; string desc;
			Dictionary<string, Dictionary<string, string>> store = ModSavePersistence.GetEntityStore(theEntity, false, out valid, out desc);
			if (!valid) { LogIgnored("ClearOwnerEntityData", "theEntity 不是有效实体（GameObject/LawnMower/GridItem）"); return; }
			string owner = CurrentOwner(Assembly.GetCallingAssembly());
			string reason = null;
			if (!ModSavePersistence.IsValidOwner(owner, out reason)) { LogIgnored("ClearOwnerEntityData", reason); return; }
			if (store != null) store.Remove(owner);
		}

		// ================= 读取：全开放 =================
		public static string GetBoardData(object theBoard, string key)
		{
			return GetBoardData(theBoard, CurrentOwner(Assembly.GetCallingAssembly()), key);
		}

		public static string GetBoardData(object theBoard, string theOwner, string key)
		{
			Board board = theBoard as Board;
			if (board == null || board.mModData == null || string.IsNullOrEmpty(theOwner) || string.IsNullOrEmpty(key)) return null;
			Dictionary<string, string> map;
			if (!board.mModData.TryGetValue(theOwner, out map) || map == null) return null;
			string value;
			return map.TryGetValue(key, out value) ? value : null;
		}

		public static string GetEntityData(object theEntity, string key)
		{
			return GetEntityData(theEntity, CurrentOwner(Assembly.GetCallingAssembly()), key);
		}

		public static string GetEntityData(object theEntity, string theOwner, string key)
		{
			bool valid; string desc;
			Dictionary<string, Dictionary<string, string>> store = ModSavePersistence.GetEntityStore(theEntity, false, out valid, out desc);
			if (!valid || store == null || string.IsNullOrEmpty(theOwner) || string.IsNullOrEmpty(key)) return null;
			Dictionary<string, string> map;
			if (!store.TryGetValue(theOwner, out map) || map == null) return null;
			string value;
			return map.TryGetValue(key, out value) ? value : null;
		}

		// ================= 发现 / 枚举：全开放 =================
		public static string[] GetBoardOwners(object theBoard)
		{
			Board board = theBoard as Board;
			if (board == null || board.mModData == null) return new string[0];
			List<string> result = new List<string>();
			foreach (KeyValuePair<string, Dictionary<string, string>> kv in board.mModData)
			{
				if (string.IsNullOrEmpty(kv.Key) || kv.Value == null || kv.Value.Count == 0) continue;
				result.Add(kv.Key);
			}
			return result.ToArray();
		}

		public static string[] GetBoardKeys(object theBoard, string theOwner)
		{
			Board board = theBoard as Board;
			if (board == null || board.mModData == null || string.IsNullOrEmpty(theOwner)) return new string[0];
			Dictionary<string, string> map;
			if (!board.mModData.TryGetValue(theOwner, out map) || map == null) return new string[0];
			List<string> result = new List<string>();
			foreach (string key in map.Keys)
				if (!IsReservedSimKey(key)) result.Add(key);
			return result.ToArray();
		}

		public static string[] GetMyBoardKeys(object theBoard)
		{
			return GetBoardKeys(theBoard, CurrentOwner(Assembly.GetCallingAssembly()));
		}

		public static string[] GetEntityOwners(object theEntity)
		{
			bool valid; string desc;
			Dictionary<string, Dictionary<string, string>> store = ModSavePersistence.GetEntityStore(theEntity, false, out valid, out desc);
			if (!valid || store == null) return new string[0];
			List<string> result = new List<string>();
			foreach (KeyValuePair<string, Dictionary<string, string>> kv in store)
			{
				if (string.IsNullOrEmpty(kv.Key) || kv.Value == null || kv.Value.Count == 0) continue;
				result.Add(kv.Key);
			}
			return result.ToArray();
		}

		public static string[] GetEntityKeys(object theEntity, string theOwner)
		{
			bool valid; string desc;
			Dictionary<string, Dictionary<string, string>> store = ModSavePersistence.GetEntityStore(theEntity, false, out valid, out desc);
			if (!valid || store == null || string.IsNullOrEmpty(theOwner)) return new string[0];
			Dictionary<string, string> map;
			if (!store.TryGetValue(theOwner, out map) || map == null) return new string[0];
			List<string> result = new List<string>(map.Keys);
			return result.ToArray();
		}

		public static string[] GetMyEntityKeys(object theEntity)
		{
			return GetEntityKeys(theEntity, CurrentOwner(Assembly.GetCallingAssembly()));
		}

		// ================= 辅助 =================
		public static int GetEntitySaveId(object theEntity)
		{
			GameObject entity = theEntity as GameObject;
			return entity != null ? entity.ModSaveId : -1;
		}
	}
}
