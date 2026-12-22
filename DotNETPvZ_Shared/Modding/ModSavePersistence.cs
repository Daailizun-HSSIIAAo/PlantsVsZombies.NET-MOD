// ============================================================================
// MOD 自定义数据存档持久化（ModSaveApi 的底层实现）。
// 原版存档 0x309 校验数之后追加自描述二进制段：原版字段与实体字节布局零改动。
// 写入隔离（owner/key 归属）、读取全开放；所有异常/超限只记录日志并安全降级，绝不让原版存读档失败。
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Sexy;

namespace Lawn.Modding
{
	internal sealed class SavedBoardKv
	{
		public string Owner;
		public string Key;
		public string Value;
	}

	internal sealed class SavedEntityKv
	{
		public int EntityId;
		public string Owner;
		public string Key;
		public string Value;
	}

	internal sealed class SavedSysInt
	{
		public int EntityId;
		public int FieldIndex;
		public int Value;
	}

	/// <summary>v3 防具尾记录：稳定 NamespacedId + 当前生命，空 Id 表示该槽不存在。</summary>
	internal sealed class SavedArmorState
	{
		public int EntityId;
		public string HeadId = string.Empty;
		public int HeadHealth;
		public string HandId = string.Empty;
		public int HandHealth;
	}

	/// <summary>存档内“新增内容数字标号 ↔ 命名空间稳定 Id”映射；Kind: 0植物 1子弹 2僵尸原型 3植物形态（TypeId=植物数字Id, SubId=形态索引）。</summary>
	internal sealed class SavedContentId
	{
		public int Kind;
		public int TypeId;
		public int SubId;
		public string NamespacedId;
	}

	internal sealed class ModSaveLoadedData
	{
		public bool HadSection;
		public readonly List<SavedBoardKv> BoardItems = new List<SavedBoardKv>();
		public readonly List<SavedEntityKv> EntityItems = new List<SavedEntityKv>();
		public readonly List<SavedSysInt> SysItems = new List<SavedSysInt>();
		public readonly List<SavedContentId> ContentItems = new List<SavedContentId>();
		public readonly List<SavedArmorState> ArmorItems = new List<SavedArmorState>();
	}

	/// <summary>持久化实体引用：GameObject 用其持久化 id；LawnMower/GridItem 非 GameObject，以列表序号生成负数合成键（同一存档内稳定）。</summary>
	internal sealed class ModSaveEntityRef
	{
		public object Target;
		public int KeyId;
		public Dictionary<string, Dictionary<string, string>> Data;
		public GameObject AsGameObject { get { return this.Target as GameObject; } }
	}

	internal static class ModSavePersistence
	{
		internal const int SectionMagic = 0x3153444D; // 'MDS1' little-endian
	internal const int SectionVersion = 3;
	internal const int LegacySectionVersion = 1;
	internal const int ContentSectionVersion = 2;
		internal const int MaxValueBytes = 64 * 1024;
		internal const int MaxOwnerCarrierBytes = 256 * 1024;
		internal const int MaxSectionTotalBytes = 1024 * 1024;
		internal const int MaxSectionPayloadBytes = MaxSectionTotalBytes - 12; // 去掉 12 字节段头
		private const int SectionOverheadBytes = 24; // 段头12 + payload 的三个 count 共12
		private const int MaxParsedRecords = 200000;
		private const string LogFileName = "mod_save.log";
		private static readonly UTF8Encoding sUtf8 = new UTF8Encoding(false);

		// ================= 日志 =================
		internal static void Log(string theMessage)
		{
			string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + theMessage;
			try { Console.WriteLine("[mod_save] " + theMessage); } catch { }
			try
			{
				string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
				if (!string.IsNullOrEmpty(docs))
				{
					string dir = Path.Combine(docs, "userdata");
					Directory.CreateDirectory(dir);
					File.AppendAllText(Path.Combine(dir, LogFileName), line + "\r\n", sUtf8);
					return;
				}
			}
			catch { }
			try
			{
				string fallbackDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mods");
				Directory.CreateDirectory(fallbackDir);
				File.AppendAllText(Path.Combine(fallbackDir, LogFileName), line + "\r\n", sUtf8);
			}
			catch { }
		}

		// ================= 写入校验辅助（ModSaveApi 复用） =================
		internal static int Utf8Bytes(string theText)
		{
			if (string.IsNullOrEmpty(theText)) return 0;
			return sUtf8.GetByteCount(theText);
		}

		internal static bool IsValidOwner(string theOwner, out string theReason)
		{
			theReason = null;
			if (string.IsNullOrEmpty(theOwner)) { theReason = "owner 不能为空"; return false; }
			if (theOwner[0] == '@') { theReason = "owner 不能以保留前缀 @ 开头"; return false; }
			return true;
		}

		internal static bool IsValidKey(string theKey, out string theReason)
		{
			theReason = null;
			if (string.IsNullOrEmpty(theKey)) { theReason = "key 不能为空"; return false; }
			if (theKey[0] == '@') { theReason = "key 不能以保留前缀 @ 开头"; return false; }
			return true;
		}

		internal static int OwnerCarrierBytes(Dictionary<string, string> theOwnerMap, string theExcludingKey)
		{
			if (theOwnerMap == null) return 0;
			int total = 0;
			foreach (KeyValuePair<string, string> kv in theOwnerMap)
			{
				if (theExcludingKey != null && string.Equals(kv.Key, theExcludingKey, StringComparison.Ordinal)) continue;
				if (kv.Value == null) continue;
				total += Utf8Bytes(kv.Key) + Utf8Bytes(kv.Value);
			}
			return total;
		}

		/// <summary>取得实体（GameObject 或 LawnMower/GridItem）的数据存储；create=false 不创建空字典。valid=false 表示不支持的对象类型。</summary>
		internal static Dictionary<string, Dictionary<string, string>> GetEntityStore(object theEntity, bool theCreate, out bool theValid, out string theDescription)
		{
			theValid = true;
			theDescription = null;
			GameObject gameObject = theEntity as GameObject;
			if (gameObject != null)
			{
				if (gameObject.mModData == null && theCreate) gameObject.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
				theDescription = "entityId=" + gameObject.ModSaveId;
				return gameObject.mModData;
			}
			LawnMower mower = theEntity as LawnMower;
			if (mower != null)
			{
				if (mower.mModData == null && theCreate) mower.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
				theDescription = "lawnmower";
				return mower.mModData;
			}
			GridItem gridItem = theEntity as GridItem;
			if (gridItem != null)
			{
				if (gridItem.mModData == null && theCreate) gridItem.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
				theDescription = "griditem";
				return gridItem.mModData;
			}
			theValid = false;
			return null;
		}

		/// <summary>写入/更新单条数据（调用方已确认 owner 隔离与载体有效）；超限返回 false 并写日志。</summary>
		internal static bool TrySetValue(Dictionary<string, Dictionary<string, string>> theStore, string theOwner, string theKey, string theValue, string theCarrierDescription, out string theReason)
		{
			theReason = null;
			string reason;
			if (!IsValidOwner(theOwner, out reason) || !IsValidKey(theKey, out reason)) { theReason = reason; return false; }
			if (theValue == null) { theReason = "value 为 null（删除请用 Remove）"; return false; }
			int valueBytes = Utf8Bytes(theValue);
			if (valueBytes > MaxValueBytes)
			{
				theReason = "单值 " + valueBytes + " 字节超过 64 KB 上限";
				Log("超限跳过写入: owner=" + theOwner + " carrier=" + theCarrierDescription + " key=" + theKey + " reason=" + theReason);
				return false;
			}
			Dictionary<string, string> ownerMap;
			if (!theStore.TryGetValue(theOwner, out ownerMap) || ownerMap == null)
			{
				ownerMap = new Dictionary<string, string>(StringComparer.Ordinal);
			}
			int existingBytes = OwnerCarrierBytes(ownerMap, theKey);
			int newBytes = existingBytes + Utf8Bytes(theKey) + valueBytes;
			if (newBytes > MaxOwnerCarrierBytes)
			{
				theReason = "该 owner 在此载体累计 " + newBytes + " 字节超过 256 KB 上限";
				Log("超限跳过写入: owner=" + theOwner + " carrier=" + theCarrierDescription + " key=" + theKey + " reason=" + theReason);
				return false;
			}
			theStore[theOwner] = ownerMap;
			ownerMap[theKey] = theValue;
			return true;
		}

		// ================= 写入存档段 =================
		private static List<SavedContentId> CollectContentManifest()
		{
			try { return ModContentRegistry.BuildSaveContentManifest(); }
			catch (Exception ex) { Log("收集内容命名空间表异常（已忽略）: " + ex.Message); return new List<SavedContentId>(); }
		}

		internal static void WriteSection(Sexy.Buffer theBuffer, Board theBoard)
		{
			try
			{
				if (theBuffer == null || theBoard == null) return;
				List<SavedBoardKv> boardItems = new List<SavedBoardKv>();
				List<SavedEntityKv> entityItems = new List<SavedEntityKv>();
				List<SavedSysInt> sysItems = new List<SavedSysInt>();
				int payloadBytes = SectionOverheadBytes; // 12 字节段头 + 三个 count
				// 1) Board 级数据
				if (theBoard.mModData != null)
				{
					foreach (KeyValuePair<string, Dictionary<string, string>> ownerKv in theBoard.mModData)
					{
						string owner = ownerKv.Key;
						Dictionary<string, string> map = ownerKv.Value;
						string reason;
						if (!IsValidOwner(owner, out reason)) { Log("保存时跳过 Board 数据: owner=" + (owner ?? "<null>") + " reason=" + reason); continue; }
						if (map == null) continue;
						int ownerBytes = 0;
						foreach (KeyValuePair<string, string> kv in map)
						{
							string key = kv.Key, value = kv.Value;
							if (!IsValidKey(key, out reason)) { Log("保存时跳过 Board 数据: owner=" + owner + " key=" + (key ?? "<null>") + " reason=" + reason); continue; }
							if (value == null) continue;
							int vb = Utf8Bytes(value), kb = Utf8Bytes(key), ob = Utf8Bytes(owner);
							if (vb > MaxValueBytes) { Log("保存时跳过超限条目: board owner=" + owner + " key=" + key + " valueBytes=" + vb); continue; }
							if (ownerBytes + kb + vb > MaxOwnerCarrierBytes) { Log("保存时跳过超限条目: board owner=" + owner + " key=" + key + " reason=owner 载体累计超过256KB"); continue; }
							int recordBytes = 4 + ob + 4 + kb + 4 + vb;
							if (payloadBytes + recordBytes > MaxSectionPayloadBytes) { Log("保存时跳过超限条目: board owner=" + owner + " key=" + key + " reason=MOD段总大小超过1MB"); continue; }
							SavedBoardKv item = new SavedBoardKv(); item.Owner = owner; item.Key = key; item.Value = value;
							boardItems.Add(item);
							ownerBytes += kb + vb; payloadBytes += recordBytes;
						}
					}
				}
				// 2) 实体级数据 + 3) 系统内置 mMod* 字段（仅非默认值逐项写入）
				List<ModSaveEntityRef> entities = CollectEntities(theBoard);
				for (int e = 0; e < entities.Count; e++)
				{
					ModSaveEntityRef entityRef = entities[e];
					if (entityRef == null || entityRef.Target == null) continue;
					GameObject entity = entityRef.AsGameObject;
					int eid = entityRef.KeyId;
					if (entityRef.Data != null)
					{
						foreach (KeyValuePair<string, Dictionary<string, string>> ownerKv in entityRef.Data)
						{
							string owner = ownerKv.Key; Dictionary<string, string> map = ownerKv.Value; string reason;
							if (!IsValidOwner(owner, out reason)) { Log("保存时跳过实体数据: entity=" + eid + " owner=" + (owner ?? "<null>") + " reason=" + reason); continue; }
							if (map == null) continue;
							int ownerBytes = 0;
							foreach (KeyValuePair<string, string> kv in map)
							{
								string key = kv.Key, value = kv.Value;
								if (!IsValidKey(key, out reason)) { Log("保存时跳过实体数据: entity=" + eid + " owner=" + owner + " key=" + (key ?? "<null>") + " reason=" + reason); continue; }
								if (value == null) continue;
								int vb = Utf8Bytes(value), kb = Utf8Bytes(key), ob = Utf8Bytes(owner);
								if (vb > MaxValueBytes) { Log("保存时跳过超限条目: entity=" + eid + " owner=" + owner + " key=" + key + " valueBytes=" + vb); continue; }
								if (ownerBytes + kb + vb > MaxOwnerCarrierBytes) { Log("保存时跳过超限条目: entity=" + eid + " owner=" + owner + " key=" + key + " reason=owner 载体累计超过256KB"); continue; }
								int recordBytes = 4 + 4 + ob + 4 + kb + 4 + vb; // entityId + owner + key + value
								if (payloadBytes + recordBytes > MaxSectionPayloadBytes) { Log("保存时跳过超限条目: entity=" + eid + " owner=" + owner + " key=" + key + " reason=MOD段总大小超过1MB"); continue; }
								SavedEntityKv item = new SavedEntityKv(); item.EntityId = eid; item.Owner = owner; item.Key = key; item.Value = value;
								entityItems.Add(item);
								ownerBytes += kb + vb; payloadBytes += recordBytes;
							}
						}
					}
					Zombie zombie = entityRef.Target as Zombie;
					if (zombie != null)
					{
						int[] values = new int[] { zombie.mModZombieDefId, zombie.mModShootInterval, zombie.mModShootCounter, zombie.mModProjectileType };
						int[] defaults = new int[] { 0, 0, 0, -1 };
						for (int f = 0; f < 4; f++)
						{
							if (values[f] == defaults[f]) continue;
							if (payloadBytes + 12 > MaxSectionPayloadBytes) { Log("保存时跳过系统条目: zombie entity=" + eid + " field=" + f + " reason=MOD段总大小超过1MB"); continue; }
							SavedSysInt s = new SavedSysInt(); s.EntityId = eid; s.FieldIndex = f; s.Value = values[f]; sysItems.Add(s); payloadBytes += 12;
						}
					}
					Plant plant = entityRef.Target as Plant;
					if (plant != null)
					{
						int[] values = new int[] { plant.mModFormIndex, plant.mModFormSwitchCooldown, plant.mModFormSunCounter, plant.mModFormAttackCounter };
						for (int f = 0; f < 4; f++)
						{
							if (values[f] == 0) continue;
							if (payloadBytes + 12 > MaxSectionPayloadBytes) { Log("保存时跳过系统条目: plant entity=" + eid + " field=" + (f + 4) + " reason=MOD段总大小超过1MB"); continue; }
							SavedSysInt s = new SavedSysInt(); s.EntityId = eid; s.FieldIndex = f + 4; s.Value = values[f]; sysItems.Add(s); payloadBytes += 12;
						}
					}
				}
				List<SavedContentId> contentItems = CollectContentManifest();
				// 内容命名空间表与 Board/Entity/Sys 共用同一真实字节预算；优先保住棋盘状态，超限时从表尾裁剪旧映射。
				for (int ci = 0; ci < contentItems.Count; ci++)
				{
					string cname = contentItems[ci].NamespacedId ?? string.Empty;
					payloadBytes += 16 + Utf8Bytes(cname);
				}
				while (contentItems.Count > 0 && payloadBytes > MaxSectionPayloadBytes)
				{
					SavedContentId last = contentItems[contentItems.Count - 1];
					payloadBytes -= 16 + Utf8Bytes(last.NamespacedId ?? string.Empty);
					contentItems.RemoveAt(contentItems.Count - 1);
					Log("保存时裁剪内容映射以维持 MOD 段预算");
				}
				List<SavedArmorState> armorItems = new List<SavedArmorState>();
				if (theBoard.mZombies != null)
				{
					for (int i = 0; i < theBoard.mZombies.Count; i++)
					{
						Zombie zombie = theBoard.mZombies[i];
						if (zombie == null) continue;
						string headId, handId;
						int headHealth, handHealth;
						bool hasHead = ModArmorApi.TryGetSavedArmor(zombie, ModArmorSlot.Head, out headId, out headHealth);
						bool hasHand = ModArmorApi.TryGetSavedArmor(zombie, ModArmorSlot.Hand, out handId, out handHealth);
						if (!hasHead && !hasHand) continue;
						SavedArmorState armor = new SavedArmorState();
						armor.EntityId = zombie.ModSaveId;
						armor.HeadId = hasHead ? headId : string.Empty;
						armor.HeadHealth = hasHead ? headHealth : 0;
						armor.HandId = hasHand ? handId : string.Empty;
						armor.HandHealth = hasHand ? handHealth : 0;
						int armorBytes = 20 + Utf8Bytes(armor.HeadId) + Utf8Bytes(armor.HandId);
						if (payloadBytes + armorBytes > MaxSectionPayloadBytes)
						{
							Log("保存时跳过防具条目: zombie entity=" + armor.EntityId + " reason=MOD段总大小超过1MB");
							continue;
						}
						armorItems.Add(armor);
						payloadBytes += armorBytes;
					}
				}
				if (boardItems.Count == 0 && entityItems.Count == 0 && sysItems.Count == 0 && contentItems.Count == 0 && armorItems.Count == 0) return;
				byte[] payload;
				using (MemoryStream ms = new MemoryStream())
				using (BinaryWriter w = new BinaryWriter(ms, sUtf8, true))
				{
					w.Write(boardItems.Count);
					for (int i = 0; i < boardItems.Count; i++) { WriteString(w, boardItems[i].Owner); WriteString(w, boardItems[i].Key); WriteString(w, boardItems[i].Value); }
					w.Write(entityItems.Count);
					for (int i = 0; i < entityItems.Count; i++) { w.Write(entityItems[i].EntityId); WriteString(w, entityItems[i].Owner); WriteString(w, entityItems[i].Key); WriteString(w, entityItems[i].Value); }
					w.Write(sysItems.Count);
					for (int i = 0; i < sysItems.Count; i++) { w.Write(sysItems[i].EntityId); w.Write(sysItems[i].FieldIndex); w.Write(sysItems[i].Value); }
					w.Write(contentItems.Count);
					for (int i = 0; i < contentItems.Count; i++) { w.Write(contentItems[i].Kind); w.Write(contentItems[i].TypeId); w.Write(contentItems[i].SubId); WriteString(w, contentItems[i].NamespacedId ?? string.Empty); }
					w.Write(armorItems.Count);
					for (int i = 0; i < armorItems.Count; i++)
					{
						SavedArmorState armor = armorItems[i];
						w.Write(armor.EntityId);
						WriteString(w, armor.HeadId ?? string.Empty);
						w.Write(armor.HeadHealth);
						WriteString(w, armor.HandId ?? string.Empty);
						w.Write(armor.HandHealth);
					}
					w.Flush();
					payload = ms.ToArray();
				}
				if (payload.Length > MaxSectionPayloadBytes) { Log("MOD 数据段超过 1MB 上限，已跳过写入，原版存档照常保存"); return; }
				theBuffer.WriteLong(SectionMagic);
				theBuffer.WriteLong(SectionVersion);
				theBuffer.WriteLong(payload.Length);
				theBuffer.mData.Write(payload, 0, payload.Length);
			}
			catch (Exception ex)
			{
				Log("写入 MOD 数据段异常（已忽略，原版存档继续）: " + ex.Message);
			}
		}

		private static void WriteString(BinaryWriter theWriter, string theValue)
		{
			byte[] bytes = sUtf8.GetBytes(theValue ?? string.Empty);
			theWriter.Write(bytes.Length);
			theWriter.Write(bytes, 0, bytes.Length);
		}

		private static List<ModSaveEntityRef> CollectEntities(Board theBoard)
		{
			List<ModSaveEntityRef> list = new List<ModSaveEntityRef>();
			Action<object> addRange = delegate(object theCollection)
			{
				System.Collections.IEnumerable enumerable = theCollection as System.Collections.IEnumerable;
				if (enumerable == null) return;
				foreach (object o in enumerable)
				{
					GameObject g = o as GameObject;
					if (g == null) continue;
					ModSaveEntityRef item = new ModSaveEntityRef();
					item.Target = g; item.KeyId = g.ModSaveId; item.Data = g.mModData;
					list.Add(item);
				}
			};
			if (theBoard.mPlants != null) addRange(theBoard.mPlants);
			if (theBoard.mZombies != null) addRange(theBoard.mZombies);
			if (theBoard.mProjectiles != null) addRange(theBoard.mProjectiles);
			if (theBoard.mCoins != null) addRange(theBoard.mCoins);
			if (theBoard.mLawnMowers != null)
			{
				for (int i = 0; i < theBoard.mLawnMowers.Count; i++)
				{
					LawnMower mower = theBoard.mLawnMowers[i];
					if (mower == null) continue;
					ModSaveEntityRef item = new ModSaveEntityRef();
					item.Target = mower; item.KeyId = -100000 - i; item.Data = mower.mModData;
					list.Add(item);
				}
			}
			if (theBoard.mGridItems != null)
			{
				for (int i = 0; i < theBoard.mGridItems.Count; i++)
				{
					GridItem grid = theBoard.mGridItems[i];
					if (grid == null) continue;
					ModSaveEntityRef item = new ModSaveEntityRef();
					item.Target = grid; item.KeyId = -2000000 - i; item.Data = grid.mModData;
					list.Add(item);
				}
			}
			return list;
		}

		// ================= 读取存档段 =================
		internal static ModSaveLoadedData ReadSection(Sexy.Buffer theBuffer)
		{
			ModSaveLoadedData result = new ModSaveLoadedData();
			try
			{
				if (theBuffer == null || theBuffer.mData == null) return result;
				long remaining = theBuffer.mData.Length - theBuffer.mData.Position;
				if (remaining < 12) return result; // 旧档/无追加段
				int magic = theBuffer.ReadLong();
				if (magic == 0) return result; // 旧存档零填充尾巴
				if (magic != SectionMagic)
				{
					Log("MOD 数据段魔数不匹配，整段丢弃: magic=0x" + magic.ToString("X8"));
					return result;
				}
				int version = theBuffer.ReadLong();
				int length = theBuffer.ReadLong();
				long payloadRemaining = theBuffer.mData.Length - theBuffer.mData.Position;
				if (length < 0 || length > payloadRemaining)
				{
					Log("MOD 数据段长度非法，整段丢弃: length=" + length + " remaining=" + payloadRemaining);
					return result;
				}
				if (version != SectionVersion && version != ContentSectionVersion && version != LegacySectionVersion)
				{
					Log("MOD 数据段版本不识别，按长度跳过: version=" + version + " length=" + length);
					theBuffer.mData.Seek(length, SeekOrigin.Current);
					return result;
				}
				if (length > MaxSectionPayloadBytes + 1024 * 1024 * 8) { Log("MOD 数据段异常过大，整段丢弃: length=" + length); return result; }
				byte[] payload = new byte[length];
				int totalRead = 0;
				while (totalRead < length)
				{
					int n = theBuffer.mData.Read(payload, totalRead, length - totalRead);
					if (n <= 0) break;
					totalRead += n;
				}
				if (totalRead != length) { Log("MOD 数据段读取不完整，整段丢弃: expected=" + length + " read=" + totalRead); return result; }
				int boardCount, entityCount, sysCount;
				using (MemoryStream ms = new MemoryStream(payload, false))
				using (BinaryReader r = new BinaryReader(ms, sUtf8))
				{
					boardCount = r.ReadInt32();
					ValidateCount(boardCount, "boardCount");
					for (int i = 0; i < boardCount; i++)
					{
						SavedBoardKv item = new SavedBoardKv();
						item.Owner = ReadString(r, ms); item.Key = ReadString(r, ms); item.Value = ReadString(r, ms);
						result.BoardItems.Add(item);
					}
					entityCount = r.ReadInt32();
					ValidateCount(entityCount, "entityCount");
					for (int i = 0; i < entityCount; i++)
					{
						SavedEntityKv item = new SavedEntityKv();
						item.EntityId = r.ReadInt32(); item.Owner = ReadString(r, ms); item.Key = ReadString(r, ms); item.Value = ReadString(r, ms);
						result.EntityItems.Add(item);
					}
					sysCount = r.ReadInt32();
					ValidateCount(sysCount, "sysCount");
					for (int i = 0; i < sysCount; i++)
					{
						SavedSysInt item = new SavedSysInt();
						item.EntityId = r.ReadInt32(); item.FieldIndex = r.ReadInt32(); item.Value = r.ReadInt32();
						result.SysItems.Add(item);
					}
					if (version >= 2)
					{
						if (ms.Length - ms.Position < 4) throw new InvalidDataException("v2+ MOD 段缺少必备 contentCount 块");
						int contentCount = r.ReadInt32();
						ValidateCount(contentCount, "contentCount");
						for (int i = 0; i < contentCount; i++)
						{
							SavedContentId item = new SavedContentId();
							item.Kind = r.ReadInt32(); item.TypeId = r.ReadInt32(); item.SubId = r.ReadInt32(); item.NamespacedId = ReadString(r, ms);
							result.ContentItems.Add(item);
						}
					}
					if (version >= 3)
					{
						if (ms.Length - ms.Position < 4) throw new InvalidDataException("v3 MOD 段缺少必备 armorCount 块");
						int armorCount = r.ReadInt32();
						ValidateCount(armorCount, "armorCount");
						for (int i = 0; i < armorCount; i++)
						{
							SavedArmorState item = new SavedArmorState();
							item.EntityId = r.ReadInt32();
							item.HeadId = ReadString(r, ms);
							item.HeadHealth = r.ReadInt32();
							item.HandId = ReadString(r, ms);
							item.HandHealth = r.ReadInt32();
							result.ArmorItems.Add(item);
						}
					}
					if (ms.Position != ms.Length) throw new InvalidDataException("MOD 数据段存在未消费或越界尾字节: position=" + ms.Position + " length=" + ms.Length);
				}
				result.HadSection = true;
				return result;
			}
			catch (Exception ex)
			{
				Log("解析 MOD 数据段失败，整段丢弃（原版存档继续读取）: " + ex.Message);
				return new ModSaveLoadedData();
			}
		}

		private static void ValidateCount(int theCount, string theName)
		{
			if (theCount < 0 || theCount > MaxParsedRecords) throw new InvalidDataException("MOD 数据段 count 非法: " + theName + "=" + theCount);
		}

		private static string ReadString(BinaryReader theReader, MemoryStream theStream)
		{
			int length = theReader.ReadInt32();
			long remaining = theStream.Length - theStream.Position;
			if (length < 0 || length > remaining) throw new InvalidDataException("MOD 数据段字符串长度非法: " + length);
			byte[] bytes = theReader.ReadBytes(length);
			if (bytes.Length != length) throw new EndOfStreamException("MOD 数据段字符串被截断");
			return sUtf8.GetString(bytes);
		}

		// ================= 读档后还原 =================
		private static int MapId(Dictionary<int, int> map, int oldId)
		{
			int mapped;
			return map != null && map.TryGetValue(oldId, out mapped) ? mapped : oldId;
		}

		/// <summary>
		/// 读档前按存档命名空间表把旧数字标号映射为当前 MOD 系统分配的新数字标号，并对当前缺失/停用的内容执行：
		/// 1) 在 ModContentRegistry 中登记不可复用墓碑（同命名空间重新加载时可认领回自己的旧号段，绝不复用给其他内容）；
		/// 2) 对引用缺失内容的实体做安全淘汰（植物/僵尸/子弹移除回池、种子包置空、僵尸缺失子弹类型恢复 -1），
		///    不再保留可能被重新分配后指向其他 MOD 的旧数字，也不再因单个缺失实体中止整个读档。
		/// 缺失的植物形态回退到基础形态 0 并重置形态计数。
		/// </summary>
		internal static void RemapLoadedContent(Board theBoard, ModSaveLoadedData theData)
		{
			if (theBoard == null || theData == null || theData.ContentItems.Count == 0) return;
			try
			{
				Dictionary<int, int>[] maps = new Dictionary<int, int>[] { new Dictionary<int, int>(), new Dictionary<int, int>(), new Dictionary<int, int>() };
				HashSet<int>[] missingTypes = new HashSet<int>[] { new HashSet<int>(), new HashSet<int>(), new HashSet<int>() };
				Dictionary<int, string>[] missingNames = new Dictionary<int, string>[] { new Dictionary<int, string>(), new Dictionary<int, string>(), new Dictionary<int, string>() };
				Dictionary<int, Dictionary<int, int>> formMaps = new Dictionary<int, Dictionary<int, int>>();
				Dictionary<int, Dictionary<int, string>> missingForms = new Dictionary<int, Dictionary<int, string>>();
				// 第一遍：解析植物/子弹/僵尸原型的内容映射；缺失项写入墓碑。
				for (int i = 0; i < theData.ContentItems.Count; i++)
				{
					SavedContentId item = theData.ContentItems[i];
					if (item == null || string.IsNullOrEmpty(item.NamespacedId)) continue;
					if (item.Kind < 0 || item.Kind > 2) continue;
					int newId;
					if (ModContentRegistry.TryResolveActiveContentId(item.Kind, item.NamespacedId, out newId))
					{
						maps[item.Kind][item.TypeId] = newId;
					}
					else
					{
						missingTypes[item.Kind].Add(item.TypeId);
						missingNames[item.Kind][item.TypeId] = item.NamespacedId;
						ModContentRegistry.TombstoneContent(item.Kind, item.TypeId, item.NamespacedId);
						Log("读档内容缺失（已登记墓碑并安全淘汰受影响实体）: " + item.NamespacedId + "（旧数字 " + item.TypeId + "）");
					}
				}
				// 第二遍：形态按 (旧植物 seed, 旧形态索引) → 新形态索引；缺失形态记录墓碑并回退基础形态。
				for (int i = 0; i < theData.ContentItems.Count; i++)
				{
					SavedContentId item = theData.ContentItems[i];
					if (item == null || item.Kind != 3 || string.IsNullOrEmpty(item.NamespacedId)) continue;
					int newSeed;
					if (!maps[0].TryGetValue(item.TypeId, out newSeed))
					{
						Dictionary<int, string> mf; if (!missingForms.TryGetValue(item.TypeId, out mf)) { mf = new Dictionary<int, string>(); missingForms[item.TypeId] = mf; }
						mf[item.SubId] = item.NamespacedId;
						continue;
					}
					ModPlantFormDefinition[] newForms = ModContentRegistry.GetPlantForms(newSeed);
					int newFormIndex = -1;
					for (int f = 0; f < newForms.Length; f++)
						if (newForms[f] != null && string.Equals(newForms[f].NamespacedId, item.NamespacedId, StringComparison.OrdinalIgnoreCase)) { newFormIndex = f; break; }
					if (newFormIndex >= 0)
					{
						Dictionary<int, int> fm; if (!formMaps.TryGetValue(item.TypeId, out fm)) { fm = new Dictionary<int, int>(); formMaps[item.TypeId] = fm; }
						fm[item.SubId] = newFormIndex;
					}
					else
					{
						Dictionary<int, string> mf; if (!missingForms.TryGetValue(item.TypeId, out mf)) { mf = new Dictionary<int, string>(); missingForms[item.TypeId] = mf; }
						mf[item.SubId] = item.NamespacedId;
						Log("读档形态缺失（将回退基础形态）: " + item.NamespacedId + "（旧种子 " + item.TypeId + " 旧索引 " + item.SubId + "）");
					}
				}

				// 植物：缺失自定义植物整株安全淘汰；形态缺失回退 0 号形态并清计数。
				Dictionary<int, int> plantOldSeeds = new Dictionary<int, int>();
				Dictionary<int, int> plantOldForms = new Dictionary<int, int>();
				for (int i = theBoard.mPlants.Count - 1; i >= 0; i--)
				{
					Plant plant = theBoard.mPlants[i];
					if (plant == null) continue;
					int oldSeed = (int)plant.mSeedType;
					if (missingTypes[0].Contains(oldSeed))
					{
						string missingId; missingNames[0].TryGetValue(oldSeed, out missingId);
						Log("读档安全淘汰植物 entityId=" + plant.ModSaveId + "：缺失内容 " + (missingId ?? oldSeed.ToString()) + "（旧 SeedType=" + oldSeed + "）");
						EvictPlant(theBoard, plant);
						continue;
					}
					plantOldSeeds[plant.ModSaveId] = oldSeed;
					plantOldForms[plant.ModSaveId] = plant.mModFormIndex;
					int newSeed;
					if (maps[0].TryGetValue(oldSeed, out newSeed)) plant.mSeedType = (SeedType)newSeed;
					int oldForm = plant.mModFormIndex;
					Dictionary<int, int> fm;
					if (formMaps.TryGetValue(oldSeed, out fm))
					{
						int mappedForm;
						if (fm.TryGetValue(oldForm, out mappedForm)) plant.mModFormIndex = mappedForm;
					}
					Dictionary<int, string> mf;
					if (missingForms.TryGetValue(oldSeed, out mf) && mf.ContainsKey(oldForm))
					{
						plant.mModFormIndex = 0;
						plant.mModFormSwitchCooldown = 0;
						plant.mModFormSunCounter = 0;
						plant.mModFormAttackCounter = 0;
						Log("读档植物 entityId=" + plant.ModSaveId + " 形态缺失回退基础形态 0");
					}
				}

				// 子弹：缺失自定义子弹安全淘汰。
				for (int i = theBoard.mProjectiles.Count - 1; i >= 0; i--)
				{
					Projectile projectile = theBoard.mProjectiles[i];
					if (projectile == null) continue;
					int oldType = (int)projectile.mProjectileType;
					if (missingTypes[1].Contains(oldType))
					{
						string missingId; missingNames[1].TryGetValue(oldType, out missingId);
						Log("读档安全淘汰子弹 entityId=" + projectile.ModSaveId + "：缺失内容 " + (missingId ?? oldType.ToString()) + "（旧 ProjectileType=" + oldType + "）");
						EvictProjectile(theBoard, projectile);
						continue;
					}
					int newType;
					if (maps[1].TryGetValue(oldType, out newType)) projectile.mProjectileType = (ProjectileType)newType;
				}

				// 僵尸：缺失原型整只安全淘汰；缺失子弹覆写恢复 -1（不保留旧数字）。
				for (int i = theBoard.mZombies.Count - 1; i >= 0; i--)
				{
					Zombie zombie = theBoard.mZombies[i];
					if (zombie == null) continue;
					int oldDef = zombie.mModZombieDefId;
					if (oldDef > 0 && missingTypes[2].Contains(oldDef))
					{
						string missingId; missingNames[2].TryGetValue(oldDef, out missingId);
						Log("读档安全淘汰僵尸 entityId=" + zombie.ModSaveId + "：缺失内容 " + (missingId ?? oldDef.ToString()) + "（旧原型 Id=" + oldDef + "）");
						EvictZombie(theBoard, zombie);
						continue;
					}
					int newDef;
					if (maps[2].TryGetValue(oldDef, out newDef)) zombie.mModZombieDefId = newDef;
					int oldProj = zombie.mModProjectileType;
					if (oldProj >= 0 && missingTypes[1].Contains(oldProj))
					{
						zombie.mModProjectileType = -1;
						Log("读档僵尸 entityId=" + zombie.ModSaveId + " 缺失自定义子弹类型 " + oldProj + "，已重置为 -1");
					}
					else
					{
						int newProj;
						if (oldProj >= 0 && maps[1].TryGetValue(oldProj, out newProj)) zombie.mModProjectileType = newProj;
					}
				}

				// 种子包：缺失植物槽位置空（SEED_NONE）；缺失入口形态回退 0。
				if (theBoard.mSeedBank != null && theBoard.mSeedBank.mSeedPackets != null)
				{
					for (int i = 0; i < theBoard.mSeedBank.mSeedPackets.Length; i++)
					{
						SeedPacket packet = theBoard.mSeedBank.mSeedPackets[i];
						if (packet == null || packet.mPacketType == SeedType.SEED_NONE) continue;
						int oldSeed = (int)packet.mPacketType;
						if (missingTypes[0].Contains(oldSeed))
						{
							string missingId; missingNames[0].TryGetValue(oldSeed, out missingId);
							packet.mPacketType = SeedType.SEED_NONE;
							packet.mModEntryFormIndex = 0;
							Log("读档清空种子包槽 " + i + "：缺失内容 " + (missingId ?? oldSeed.ToString()));
							continue;
						}
						int newSeed;
						if (maps[0].TryGetValue(oldSeed, out newSeed)) packet.mPacketType = (SeedType)newSeed;
						int oldForm = packet.mModEntryFormIndex;
						Dictionary<int, int> fm;
						if (formMaps.TryGetValue(oldSeed, out fm))
						{
							int mappedForm;
							if (fm.TryGetValue(oldForm, out mappedForm)) packet.mModEntryFormIndex = mappedForm;
						}
						Dictionary<int, string> mf;
						if (missingForms.TryGetValue(oldSeed, out mf) && mf.ContainsKey(oldForm)) packet.mModEntryFormIndex = 0;
					}
				}

				// 系统字段：只应用已解析的新 Id；缺失项写入安全默认值（0 / -1），不写回旧数字。
				for (int i = 0; i < theData.SysItems.Count; i++)
				{
					SavedSysInt item = theData.SysItems[i];
					if (item.FieldIndex == 0)
					{
						if (missingTypes[2].Contains(item.Value)) item.Value = 0;
						else { int nv; if (maps[2].TryGetValue(item.Value, out nv)) item.Value = nv; }
					}
					else if (item.FieldIndex == 3)
					{
						if (item.Value >= 0 && missingTypes[1].Contains(item.Value)) item.Value = -1;
						else { int nv; if (maps[1].TryGetValue(item.Value, out nv)) item.Value = nv; }
					}
					else if (item.FieldIndex == 4)
					{
						int oldSeed;
						if (plantOldSeeds.TryGetValue(item.EntityId, out oldSeed))
						{
							if (missingTypes[0].Contains(oldSeed)) { item.Value = 0; }
							else
							{
								Dictionary<int, int> fm;
								if (formMaps.TryGetValue(oldSeed, out fm))
								{
									int mappedForm;
									if (fm.TryGetValue(item.Value, out mappedForm)) item.Value = mappedForm;
								}
								Dictionary<int, string> mf;
								if (missingForms.TryGetValue(oldSeed, out mf) && mf.ContainsKey(plantOldForms.ContainsKey(item.EntityId) ? plantOldForms[item.EntityId] : item.Value)) item.Value = 0;
							}
						}
					}
				}
			}
			catch (Exception ex) { Log("内容命名空间映射/安全淘汰异常（已忽略，继续读取）: " + ex.Message); }
		}

		private static void EvictPlant(Board theBoard, Plant thePlant)
		{
			if (theBoard == null || thePlant == null) return;
			try { theBoard.mPlants.Remove(thePlant); } catch { }
			try { thePlant.mDead = true; } catch { }
			try { thePlant.PrepareForReuse(); } catch { }
		}

		private static void EvictProjectile(Board theBoard, Projectile theProjectile)
		{
			if (theBoard == null || theProjectile == null) return;
			try { theBoard.mProjectiles.Remove(theProjectile); } catch { }
			try { theProjectile.mDead = true; } catch { }
			try { theProjectile.PrepareForReuse(); } catch { }
		}

		private static void EvictZombie(Board theBoard, Zombie theZombie)
		{
			if (theBoard == null || theZombie == null) return;
			List<List<Zombie>> rows = new List<List<Zombie>> { theBoard.mZombiesRow1, theBoard.mZombiesRow2, theBoard.mZombiesRow3, theBoard.mZombiesRow4, theBoard.mZombiesRow5, theBoard.mZombiesRow6 };
			try { theBoard.mZombies.Remove(theZombie); } catch { }
			for (int i = 0; i < rows.Count; i++)
			{
				if (rows[i] == null) continue;
				try { rows[i].RemoveAll(delegate(Zombie z) { return object.ReferenceEquals(z, theZombie); }); } catch { }
			}
			try { theZombie.mDead = true; } catch { }
			try { theZombie.PrepareForReuse(); } catch { }
		}

		internal static void ApplyLoaded(Board theBoard, ModSaveLoadedData theData)
		{
			if (theBoard == null || theData == null) return;
			try
			{
				Dictionary<int, ModSaveEntityRef> lookup = new Dictionary<int, ModSaveEntityRef>();
				List<ModSaveEntityRef> entities = CollectEntities(theBoard);
				for (int i = 0; i < entities.Count; i++)
				{
					ModSaveEntityRef g = entities[i];
					if (g != null && !lookup.ContainsKey(g.KeyId)) lookup[g.KeyId] = g;
				}
				for (int i = 0; i < theData.BoardItems.Count; i++)
				{
					SavedBoardKv item = theData.BoardItems[i];
					TryApplyKv(theBoard.mModData, item.Owner, item.Key, item.Value, "board");
				}
				for (int i = 0; i < theData.EntityItems.Count; i++)
				{
					SavedEntityKv item = theData.EntityItems[i];
					ModSaveEntityRef target;
					if (!lookup.TryGetValue(item.EntityId, out target))
					{
						Log("还原实体数据失败：找不到实体 entityId=" + item.EntityId + " owner=" + item.Owner + " key=" + item.Key + "（已跳过）");
						continue;
					}
					TryApplyKv(target.Data, item.Owner, item.Key, item.Value, "entity(" + item.EntityId + ")");
				}
				for (int i = 0; i < theData.SysItems.Count; i++)
				{
					SavedSysInt item = theData.SysItems[i];
					ModSaveEntityRef targetRef;
					if (!lookup.TryGetValue(item.EntityId, out targetRef))
					{
						Log("还原系统条目失败：找不到实体 entityId=" + item.EntityId + " field=" + item.FieldIndex + "（已跳过）");
						continue;
					}
					GameObject target = targetRef.AsGameObject;
					if (target == null)
					{
						Log("系统条目仅支持 GameObject 实体: entityId=" + item.EntityId + " field=" + item.FieldIndex + "（已跳过）");
						continue;
					}
					if (item.FieldIndex >= 0 && item.FieldIndex <= 3)
					{
						Zombie zombie = target as Zombie;
						if (zombie == null) { Log("系统条目类型不符（期望 Zombie）: entityId=" + item.EntityId + " field=" + item.FieldIndex + "（已跳过）"); continue; }
						switch (item.FieldIndex)
						{
							case 0:
								zombie.mModZombieDefId = item.Value;
								ModContentRegistry.ReapplyZombieTintFromArchetype(zombie);
								break;
							case 1: zombie.mModShootInterval = item.Value; break;
							case 2: zombie.mModShootCounter = item.Value; break;
							case 3: zombie.mModProjectileType = item.Value; break;
						}
					}
					else if (item.FieldIndex >= 4 && item.FieldIndex <= 7)
					{
						Plant plant = target as Plant;
						if (plant == null) { Log("系统条目类型不符（期望 Plant）: entityId=" + item.EntityId + " field=" + item.FieldIndex + "（已跳过）"); continue; }
						switch (item.FieldIndex)
						{
							case 4: plant.mModFormIndex = item.Value; break;
							case 5: plant.mModFormSwitchCooldown = item.Value; break;
							case 6: plant.mModFormSunCounter = item.Value; break;
							case 7: plant.mModFormAttackCounter = item.Value; break;
						}
					}
					else
					{
						Log("未知系统条目 fieldIndex=" + item.FieldIndex + " entityId=" + item.EntityId + "（已跳过）");
					}
				}
				for (int i = 0; i < theData.ArmorItems.Count; i++)
				{
					SavedArmorState item = theData.ArmorItems[i];
					try
					{
						ModSaveEntityRef targetRef;
						if (!lookup.TryGetValue(item.EntityId, out targetRef) || targetRef == null)
						{
							Log("还原防具失败：找不到实体 entityId=" + item.EntityId + "（已跳过）");
							continue;
						}
						Zombie zombie = targetRef.AsGameObject as Zombie;
						if (zombie == null)
						{
							Log("还原防具失败：实体不是 Zombie entityId=" + item.EntityId + "（已跳过）");
							continue;
						}
						ModArmorApi.RestoreSavedSlots(zombie, item.HeadId, item.HeadHealth, item.HandId, item.HandHealth);
					}
					catch (Exception ex)
					{
						Log("还原防具异常（已跳过该僵尸）: entityId=" + item.EntityId + " error=" + ex.Message);
					}
				}
				// 定义级动画轨道规则在读档恢复 mModZombieDefId / 形态后按当前定义重施加；运行时单体覆盖按设计不入存档。
				ApplyLoadedTrackRules(theBoard);
			}
			catch (Exception ex)
			{
				Log("还原 MOD 数据异常（已忽略，读档继续）: " + ex.Message);
			}
		}

		/// <summary>读档恢复系统字段（自定义僵尸原型 Id、植物形态）后重新施加当前定义声明的动画轨道规则。</summary>
		private static void ApplyLoadedTrackRules(Board theBoard)
		{
			if (theBoard == null) return;
			try
			{
				if (theBoard.mZombies != null)
				{
					for (int i = 0; i < theBoard.mZombies.Count; i++)
					{
						Zombie z = theBoard.mZombies[i];
						if (z == null || z.mModZombieDefId <= 0) continue;
						ModZombieArchetypeDefinition def = ModContentRegistry.GetZombieArchetype(z.mModZombieDefId);
						if (def != null && def.IsActive)
						{
							// 读档重建的僵尸只有原版基础外观：先重新套用自定义主体/头部/附件动画（否则 TrackRules 隐藏头轨后会变成无头），再施加 TrackRules。
							System.Collections.Generic.List<ModEntityAnimationBinding> animations = ModContentRegistry.ResolveZombieAnimations(def);
							if (animations != null && animations.Count > 0)
							{
								try { ModEntityAnimationApi.ApplyBindings(z, animations, ModContentRegistry.ResolveZombieAnimationOwner(def)); ModEntityAnimationApi.EnforceAttachmentTransforms(z); }
								catch (Exception animEx) { Log("读档重施加自定义动画异常（已忽略）: " + animEx.Message); }
							}
							if (def.TrackRules != null && def.TrackRules.Count > 0) ModAnimTrackApi.ApplyTrackRules(z, def.TrackRules);
							ModContentRegistry.RestoreNativeArmorAfterLoad(z, def);
						}
					}
				}
				if (theBoard.mPlants != null)
				{
					for (int i = 0; i < theBoard.mPlants.Count; i++)
					{
						Plant p = theBoard.mPlants[i];
						if (p == null) continue;
						ModPlantDefinition def = ModContentRegistry.GetPlantDefinition((int)p.mSeedType);
						if (def != null && def.IsActive && def.TrackRules != null && def.TrackRules.Count > 0) ModAnimTrackApi.ApplyTrackRules(p, def.TrackRules);
					}
				}
			}
			catch (Exception ex) { Log("读档重施加轨道规则异常（已忽略）: " + ex.Message); }
		}

		private static void TryApplyKv(Dictionary<string, Dictionary<string, string>> theStore, string theOwner, string theKey, string theValue, string theContext)
		{
			if (theStore == null) return;
			string reason = null;
			if (!IsValidOwner(theOwner, out reason) || !IsValidKey(theKey, out reason))
			{
				Log("还原时跳过非法条目: " + theContext + " owner=" + (theOwner ?? "<null>") + " key=" + (theKey ?? "<null>") + " reason=" + reason);
				return;
			}
			if (theValue == null) return;
			int valueBytes = Utf8Bytes(theValue);
			if (valueBytes > MaxValueBytes)
			{
				Log("还原时跳过超限条目: " + theContext + " owner=" + theOwner + " key=" + theKey + " valueBytes=" + valueBytes);
				return;
			}
			Dictionary<string, string> ownerMap;
			if (!theStore.TryGetValue(theOwner, out ownerMap) || ownerMap == null) ownerMap = new Dictionary<string, string>(StringComparer.Ordinal);
			int existing = OwnerCarrierBytes(ownerMap, theKey);
			int keyBytes = Utf8Bytes(theKey);
			if (existing + keyBytes + valueBytes > MaxOwnerCarrierBytes)
			{
				Log("还原时跳过超限条目: " + theContext + " owner=" + theOwner + " key=" + theKey + " reason=owner 载体累计超过256KB");
				return;
			}
			theStore[theOwner] = ownerMap;
			ownerMap[theKey] = theValue;
		}

		internal static void EnsureEntityNextIdAbove(Board theBoard)
		{
			if (theBoard == null) return;
			try
			{
				int maxId = -1;
				List<ModSaveEntityRef> entities = CollectEntities(theBoard);
				for (int i = 0; i < entities.Count; i++)
				{
					GameObject g = entities[i] != null ? entities[i].AsGameObject : null;
					if (g != null && g.ModSaveId > maxId) maxId = g.ModSaveId;
				}
				GameObject.EnsureNextIdAbove(maxId);
			}
			catch (Exception ex)
			{
				Log("修复 nextId 异常（已忽略）: " + ex.Message);
			}
		}

		// ================= 卸载清理（只清内存，不删存档文件） =================
		internal static int PurgeOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			try
			{
				LawnApp app = Sexy.GlobalStaticVars.gLawnApp as LawnApp;
				Board board = app != null ? app.mBoard : null;
				return PurgeOwner(board, theOwnerId);
			}
			catch (Exception ex)
			{
				Log("清理 owner 内存数据异常（已忽略）: " + ex.Message);
				return 0;
			}
		}

		internal static int PurgeOwner(Board theBoard, string theOwnerId)
		{
			if (theBoard == null || string.IsNullOrEmpty(theOwnerId)) return 0;
			try
			{
				Board board = theBoard;
				int removed = 0;
				if (board.mModData != null && board.mModData.Remove(theOwnerId)) removed++;
				List<ModSaveEntityRef> entities = CollectEntities(board);
				for (int i = 0; i < entities.Count; i++)
				{
					Dictionary<string, Dictionary<string, string>> data = entities[i] != null ? entities[i].Data : null;
					if (data != null && data.Remove(theOwnerId)) removed++;
				}
				if (removed > 0) Log("MOD 卸载清理内存数据: owner=" + theOwnerId + " carriers=" + removed + "（存档文件中的历史数据保留）");
				return removed;
			}
			catch (Exception ex)
			{
				Log("清理 owner 内存数据异常（已忽略）: " + ex.Message);
				return 0;
			}
		}
	}
}
