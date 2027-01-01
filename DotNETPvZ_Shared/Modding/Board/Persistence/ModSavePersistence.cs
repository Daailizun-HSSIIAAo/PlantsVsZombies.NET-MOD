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

	/// <summary>v4：MOD 自定义格位物品运行时状态（定义命名空间 Id + 位置/计时/业务字段；Data 任意对象不入档，请用实体 KV）。</summary>
	internal sealed class SavedModGridItemState
	{
		public string DefinitionId = string.Empty;
		public int GridX, GridY;
		public float X, Y;
		public int Width, Height, LayerOrder;
		public int Age, Timer, Timer2;
		public float CustomFloat;
		// v5：每实例统一战斗元数据（允许同一定义生成不同阵营/阻挡行为的土壁）。
		public bool HasCombatMetadata;
		public ModGridFaction Faction;
		public bool Destructible, TargetableByPlants, TargetableByZombies, BlocksZombieMovement, BlocksPlantProjectiles, BlocksZombieProjectiles;
		public int Health, MaxHealth;
		public ModGridZombieInteraction ZombieInteractions;
	}

	/// <summary>v4：MOD 自定义金币/阳光投影运行时状态（定义命名空间 Id + 坐标/速度/计时/业务字段）。</summary>
	internal sealed class SavedModCoinState
	{
		public string DefinitionId = string.Empty;
		public float X, Y, VelocityX, VelocityY;
		public int Width, Height, LayerOrder;
		public int Age, Timer, Timer2;
		public float CustomFloat;
		public bool UseDefaultMotion;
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
		// ---- v4 运行时持久块（均为可选块：v1~v3 旧档读出为空，v4 缺失尾部也安全降级）----
		public readonly List<ModStatusSavedState> StatusItems = new List<ModStatusSavedState>();
		public readonly List<SavedModGridItemState> ModGridItems = new List<SavedModGridItemState>();
		public readonly List<SavedModCoinState> ModCoins = new List<SavedModCoinState>();
		public readonly List<ModGridAttributeSavedState> GridAttributes = new List<ModGridAttributeSavedState>();
		public string AppliedMapId = string.Empty;
		/// <summary>v7：存档写入时的内容指纹（协议/游戏版本/基础内容版本/玩法 MOD 顺序、版本、摘要）；旧档为 null。</summary>
		public ModContentFingerprint SavedFingerprint;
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
		internal const int SectionMagic = 0x3153444D; // 'MDS1' 的小端序整数值
		/// <summary>v7 = v6 + 内容指纹（协议/游戏版本/基础内容版本/玩法 MOD 顺序+版本+摘要）。</summary>
	internal const int SectionVersion = 7;
		internal const int LegacySectionVersion = 1;
		internal const int ContentSectionVersion = 2;
		internal const int ArmorSectionVersion = 3;
		internal const int FingerprintSectionVersion = 7;
		internal const int MaxValueBytes = 64 * 1024;
		internal const int MaxOwnerCarrierBytes = 256 * 1024;
		internal const int MaxSectionTotalBytes = 1024 * 1024;
		internal const int MaxSectionPayloadBytes = MaxSectionTotalBytes - 12; // 去掉 12 字节段头
		private const int SectionOverheadBytes = 12 * sizeof(int); // 十个计数 + 地图 Id + 指纹两字符串的长度字段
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
				// 无头验证（--mod-verify）不写入“我的文档”，日志改留在测试安装目录下的 Mods 子目录。
				string docs = Array.IndexOf(Environment.GetCommandLineArgs(), "--mod-verify") >= 0
					? null : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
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
			ModGridItem modGridItem = theEntity as ModGridItem;
			if (modGridItem != null)
			{
				if (modGridItem.mModData == null && theCreate) modGridItem.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
				theDescription = "mod_griditem:" + modGridItem.DefinitionId;
				return modGridItem.mModData;
			}
			ModCoin modCoin = theEntity as ModCoin;
			if (modCoin != null)
			{
				if (modCoin.mModData == null && theCreate) modCoin.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
				theDescription = "mod_coin:" + modCoin.DefinitionId;
				return modCoin.mModData;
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
		private static List<SavedContentId> CollectContentManifest(Board board)
		{
			var seeds = new HashSet<int>();
			var forms = new HashSet<(int, int)>();
			var shots = new HashSet<int>();
			var zombies = new HashSet<int>();
			if (board.mPlants != null) foreach (Plant p in board.mPlants)
				if (p != null) { seeds.Add((int)p.mSeedType); forms.Add(((int)p.mSeedType, p.mModFormIndex)); }
			if (board.mSeedBank?.mSeedPackets != null) foreach (SeedPacket p in board.mSeedBank.mSeedPackets)
				if (p != null) { seeds.Add((int)p.mPacketType); forms.Add(((int)p.mPacketType, p.mModEntryFormIndex)); }
			if (board.mProjectiles != null) foreach (Projectile p in board.mProjectiles)
				if (p != null) shots.Add((int)p.mProjectileType);
			if (board.mZombies != null) foreach (Zombie z in board.mZombies)
				if (z != null) { zombies.Add(z.mModZombieDefId); shots.Add(z.mModProjectileType); }
			var manifest = ModContentRegistry.BuildSaveContentManifest();
			manifest.RemoveAll(x => x.Kind == 0 ? !seeds.Contains(x.TypeId) :
				x.Kind == 1 ? !shots.Contains(x.TypeId) :
				x.Kind == 2 ? !zombies.Contains(x.TypeId) : !forms.Contains((x.TypeId, x.SubId)));
			return manifest;
		}

		internal static bool WriteSection(Sexy.Buffer theBuffer, Board theBoard)
		{
			try
			{
				if (theBuffer == null || theBoard == null) return false;
				List<SavedBoardKv> boardItems = new List<SavedBoardKv>();
				List<SavedEntityKv> entityItems = new List<SavedEntityKv>();
				List<SavedSysInt> sysItems = new List<SavedSysInt>();
				// 在接纳任何可选数据之前，先为完整的 ID 映射表预留空间。
				int payloadBytes = SectionOverheadBytes;
				int kills = ModLevelTraitsApi.GetKillCount(theBoard);
				int deaths = ModLevelTraitsApi.GetPlantDeathCount(theBoard);
				if (kills != 0 || deaths != 0)
				{
					var counters = new SavedBoardKv { Owner = "@core", Key = "counters", Value = kills + "," + deaths };
					boardItems.Add(counters);
					payloadBytes += 12 + Utf8Bytes(counters.Owner) + Utf8Bytes(counters.Key) + Utf8Bytes(counters.Value);
				}
				List<SavedContentId> contentItems = CollectContentManifest(theBoard);
				for (int ci = 0; ci < contentItems.Count; ci++)
				{
					string cname = contentItems[ci].NamespacedId ?? string.Empty;
					payloadBytes += 16 + Utf8Bytes(cname);
				}
				if (payloadBytes > MaxSectionPayloadBytes) { Log("内容映射超出 MOD 段容量，无法安全保存完整映射"); return false; }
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
				List<ModSaveEntityRef> entities = CollectEntities(theBoard, saveActiveOnly: true);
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
								int recordBytes = 4 + 4 + ob + 4 + kb + 4 + vb; // 记录字节数 = entityId + owner + key + value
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
						// 字段索引 4 = mModFromInitialWavePlan(0/1)："由预置出怪计划生成"标记，ModWaveApi 查询依赖；旧档无此索引天然跳过。
						int[] values = new int[] { zombie.mModZombieDefId, zombie.mModShootInterval, zombie.mModShootCounter, zombie.mModProjectileType, zombie.mModFromInitialWavePlan ? 1 : 0 };
						int[] defaults = new int[] { 0, 0, 0, -1, 0 };
						for (int f = 0; f < 5; f++)
						{
							if (values[f] == defaults[f]) continue;
							if (payloadBytes + 12 > MaxSectionPayloadBytes) { Log("保存时跳过系统条目: zombie entity=" + eid + " field=" + f + " reason=MOD段总大小超过1MB"); continue; }
							SavedSysInt s = new SavedSysInt(); s.EntityId = eid; s.FieldIndex = f; s.Value = values[f]; sysItems.Add(s); payloadBytes += 12;
						}
					}
					Plant plant = entityRef.Target as Plant;
					if (plant != null)
					{
						// 字段索引 8 = mModFormBaseMaxHealth：形态系统基血量，防止读档后被按当前形态血量错误懒再推导（ModContentRegistry 形态切换路径）。
						int[] values = new int[] { plant.mModFormIndex, plant.mModFormSwitchCooldown, plant.mModFormSunCounter, plant.mModFormAttackCounter, plant.mModFormBaseMaxHealth };
						for (int f = 0; f < 5; f++)
						{
							if (values[f] == 0) continue;
							if (payloadBytes + 12 > MaxSectionPayloadBytes) { Log("保存时跳过系统条目: plant entity=" + eid + " field=" + (f + 4) + " reason=MOD段总大小超过1MB"); continue; }
							SavedSysInt s = new SavedSysInt(); s.EntityId = eid; s.FieldIndex = f + 4; s.Value = values[f]; sysItems.Add(s); payloadBytes += 12;
						}
					}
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
				// 4) v4 运行时持久块：状态实例、自定义格位物品、自定义金币、格位属性、生效地图。
				//    这些数据与 Board/Entity KV 共用 1MB MOD 段预算；正常体积很小，极端超限时从低优先级逐条裁剪并记录日志。
				List<ModStatusSavedState> statusItems = ModStatusRegistry.ExportBoardStatuses(theBoard);
				List<SavedModGridItemState> modGridItemStates = new List<SavedModGridItemState>();
				if (theBoard.mModGridItems != null)
				{
					for (int i = 0; i < theBoard.mModGridItems.Count; i++)
					{
						ModGridItem item = theBoard.mModGridItems[i];
						if (!ModWorldRuntime.IsLive(item)) continue;
						SavedModGridItemState s = new SavedModGridItemState();
						s.DefinitionId = item.mDefinition.NamespacedId;
						s.GridX = item.GridX; s.GridY = item.GridY; s.X = item.X; s.Y = item.Y;
						s.Width = item.Width; s.Height = item.Height; s.LayerOrder = item.LayerOrder;
						s.Age = item.Age; s.Timer = item.Timer; s.Timer2 = item.Timer2; s.CustomFloat = item.CustomFloat;
						s.HasCombatMetadata = true; s.Faction = item.Faction; s.Destructible = item.Destructible; s.TargetableByPlants = item.TargetableByPlants; s.TargetableByZombies = item.TargetableByZombies; s.BlocksZombieMovement = item.BlocksZombieMovement; s.BlocksPlantProjectiles = item.BlocksPlantProjectiles; s.BlocksZombieProjectiles = item.BlocksZombieProjectiles; s.ZombieInteractions = item.ZombieInteractions; s.Health = item.Health; s.MaxHealth = item.MaxHealth;
						modGridItemStates.Add(s);
					}
				}
				List<SavedModCoinState> modCoinStates = new List<SavedModCoinState>();
				if (theBoard.mModCoins != null)
				{
					for (int i = 0; i < theBoard.mModCoins.Count; i++)
					{
						ModCoin coin = theBoard.mModCoins[i];
						if (!ModWorldRuntime.IsLive(coin)) continue;
						SavedModCoinState s = new SavedModCoinState();
						s.DefinitionId = coin.mDefinition.NamespacedId;
						s.X = coin.X; s.Y = coin.Y; s.VelocityX = coin.VelocityX; s.VelocityY = coin.VelocityY;
						s.Width = coin.Width; s.Height = coin.Height; s.LayerOrder = coin.LayerOrder;
						s.Age = coin.Age; s.Timer = coin.Timer; s.Timer2 = coin.Timer2; s.CustomFloat = coin.CustomFloat;
						s.UseDefaultMotion = coin.UseDefaultMotion;
						modCoinStates.Add(s);
					}
				}
				List<ModGridAttributeSavedState> gridAttrStates = ModGridApi.ExportBoardAttributes(theBoard);
				string appliedMapId = ModMapRegistry.ExportAppliedMapId(theBoard);
				// v7 内容指纹：无论是否存在其它 MOD 运行时数据都写入，确保“无 MOD 存档 → 新增玩法 MOD”也能被判定不兼容。
				ModContentFingerprint fingerprint = ModSaveContentFingerprint.ComputeCurrent();
				string fingerprintJson = ModSaveContentFingerprint.Serialize(fingerprint);
				string fingerprintHash = fingerprint != null ? (fingerprint.Hash ?? string.Empty) : string.Empty;
				int fingerprintBytes = 4 + Utf8Bytes(fingerprintJson) + 4 + Utf8Bytes(fingerprintHash);
				if (payloadBytes + fingerprintBytes > MaxSectionPayloadBytes) { Log("内容指纹超出 MOD 段容量，取消保存"); return false; }
				payloadBytes += fingerprintBytes;
				byte[] payload;
				while (true)
				{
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
						// ---- v4 运行时数据块 ----
						w.Write(statusItems.Count);
						for (int i = 0; i < statusItems.Count; i++)
						{
							ModStatusSavedState s = statusItems[i];
							w.Write(s.EntityId); WriteString(w, s.StatusId ?? string.Empty); w.Write(s.RemainingTicks); w.Write(s.Stacks); w.Write(s.NextTickIn);
						}
						w.Write(modGridItemStates.Count);
						for (int i = 0; i < modGridItemStates.Count; i++)
						{
							SavedModGridItemState s = modGridItemStates[i];
							WriteString(w, s.DefinitionId ?? string.Empty);
							w.Write(s.GridX); w.Write(s.GridY); w.Write(s.X); w.Write(s.Y);
							w.Write(s.Width); w.Write(s.Height); w.Write(s.LayerOrder);
							w.Write(s.Age); w.Write(s.Timer); w.Write(s.Timer2); w.Write(s.CustomFloat);
							w.Write((int)s.Faction); w.Write(s.Destructible); w.Write(s.TargetableByPlants); w.Write(s.TargetableByZombies); w.Write(s.BlocksZombieMovement); w.Write(s.BlocksPlantProjectiles); w.Write(s.BlocksZombieProjectiles); w.Write(s.Health); w.Write(s.MaxHealth);
							w.Write((int)s.ZombieInteractions);
						}
						w.Write(modCoinStates.Count);
						for (int i = 0; i < modCoinStates.Count; i++)
						{
							SavedModCoinState s = modCoinStates[i];
							WriteString(w, s.DefinitionId ?? string.Empty);
							w.Write(s.X); w.Write(s.Y); w.Write(s.VelocityX); w.Write(s.VelocityY);
							w.Write(s.Width); w.Write(s.Height); w.Write(s.LayerOrder);
							w.Write(s.Age); w.Write(s.Timer); w.Write(s.Timer2); w.Write(s.CustomFloat); w.Write(s.UseDefaultMotion);
						}
						w.Write(gridAttrStates.Count);
						for (int i = 0; i < gridAttrStates.Count; i++)
						{
							ModGridAttributeSavedState s = gridAttrStates[i];
							WriteString(w, s.AttributeId ?? string.Empty);
							w.Write(s.Cells.Count);
							for (int c = 0; c < s.Cells.Count; c++) { w.Write(s.Cells[c].X); w.Write(s.Cells[c].Y); w.Write(s.Cells[c].Value); }
							w.Write(s.Rows.Count);
							for (int r = 0; r < s.Rows.Count; r++) { w.Write(s.Rows[r].Row); w.Write(s.Rows[r].Value); }
						}
						WriteString(w, appliedMapId ?? string.Empty);
						// v7：内容指纹（JSON + 哈希），不参与预算裁剪。
						WriteString(w, fingerprintJson ?? string.Empty);
						WriteString(w, fingerprintHash ?? string.Empty);
						w.Flush();
						payload = ms.ToArray();
					}
					if (payload.Length <= MaxSectionPayloadBytes) break;
					// 预算裁剪：金币 → 自定义物品 → 地图 → 属性 → 状态 → 防具。棋盘/实体 KV 与格位业务状态优先保留。
					if (modCoinStates.Count > 0) { modCoinStates.RemoveAt(modCoinStates.Count - 1); Log("保存时裁剪 1 条自定义金币以维持 MOD 段 1MB 预算"); continue; }
					if (modGridItemStates.Count > 0) { modGridItemStates.RemoveAt(modGridItemStates.Count - 1); Log("保存时裁剪 1 条自定义格位物品以维持 MOD 段 1MB 预算"); continue; }
					if (!string.IsNullOrEmpty(appliedMapId)) { appliedMapId = string.Empty; Log("保存时跳过生效地图记录以维持 MOD 段 1MB 预算"); continue; }
					if (gridAttrStates.Count > 0) { gridAttrStates.RemoveAt(gridAttrStates.Count - 1); Log("保存时裁剪 1 组格位属性以维持 MOD 段 1MB 预算"); continue; }
					if (statusItems.Count > 0) { statusItems.RemoveAt(statusItems.Count - 1); Log("保存时裁剪 1 条状态实例以维持 MOD 段 1MB 预算"); continue; }
					if (armorItems.Count > 0) { armorItems.RemoveAt(armorItems.Count - 1); Log("保存时裁剪 1 条防具状态以维持 MOD 段 1MB 预算"); continue; }
					Log("MOD 数据段超过 1MB 上限，取消保存");
					return false;
				}
				theBuffer.WriteLong(SectionMagic);
				theBuffer.WriteLong(SectionVersion);
				theBuffer.WriteLong(payload.Length);
				theBuffer.mData.Write(payload, 0, payload.Length);
				return true;
			}
			catch (Exception ex)
			{
				Log("写入 MOD 数据段异常，取消保存: " + ex.Message);
				return false;
			}
		}

		private static void WriteString(BinaryWriter theWriter, string theValue)
		{
			byte[] bytes = sUtf8.GetBytes(theValue ?? string.Empty);
			theWriter.Write(bytes.Length);
			theWriter.Write(bytes, 0, bytes.Length);
		}

		private const int GridSaveKey = -3000000;
		private const int CoinSaveKey = -4000000;

		private static List<ModSaveEntityRef> CollectEntities(Board theBoard, bool includeWorld = true, bool saveActiveOnly = false)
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
				if (!includeWorld) return list;
				// v4 的键是对象在序列化块中的位置，而不是在棋盘列表中的位置。必须与写入方
				// 使用同一套过滤条件（跳过空引用与已死亡对象；写入时还会跳过非存活对象），
				// 这样等待清理的对象也不会造成键错位。
				if (theBoard.mModGridItems != null)
				{
					int key = GridSaveKey;
					for (int i = 0; i < theBoard.mModGridItems.Count; i++)
					{
						ModGridItem modItem = theBoard.mModGridItems[i];
						if (modItem == null || modItem.IsDead || (saveActiveOnly && !ModWorldRuntime.IsLive(modItem))) continue;
						ModSaveEntityRef item = new ModSaveEntityRef();
						item.Target = modItem; item.KeyId = key--; item.Data = modItem.mModData;
						list.Add(item);
					}
				}
				if (theBoard.mModCoins != null)
				{
					int key = CoinSaveKey;
					for (int i = 0; i < theBoard.mModCoins.Count; i++)
					{
						ModCoin modCoin = theBoard.mModCoins[i];
						if (modCoin == null || modCoin.IsDead || (saveActiveOnly && !ModWorldRuntime.IsLive(modCoin))) continue;
						ModSaveEntityRef item = new ModSaveEntityRef();
						item.Target = modCoin; item.KeyId = key--; item.Data = modCoin.mModData;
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
				if (version < LegacySectionVersion || version > SectionVersion)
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
					if (version >= 4)
					{
						if (ms.Length - ms.Position < 4) throw new InvalidDataException("v4 MOD 段缺少必备 statusCount 块");
						int statusCount = r.ReadInt32();
						ValidateCount(statusCount, "statusCount");
						for (int i = 0; i < statusCount; i++)
						{
							ModStatusSavedState item = new ModStatusSavedState();
							item.EntityId = r.ReadInt32();
							item.StatusId = ReadString(r, ms);
							item.RemainingTicks = r.ReadInt32();
							item.Stacks = r.ReadInt32();
							item.NextTickIn = r.ReadInt32();
							result.StatusItems.Add(item);
						}
						if (ms.Length - ms.Position < 4) throw new InvalidDataException("v4 MOD 段缺少 modGridItemCount 块");
						int modGridItemCount = r.ReadInt32();
						ValidateCount(modGridItemCount, "modGridItemCount");
						for (int i = 0; i < modGridItemCount; i++)
						{
							SavedModGridItemState item = new SavedModGridItemState();
							item.DefinitionId = ReadString(r, ms);
							item.GridX = r.ReadInt32(); item.GridY = r.ReadInt32(); item.X = r.ReadSingle(); item.Y = r.ReadSingle();
							item.Width = r.ReadInt32(); item.Height = r.ReadInt32(); item.LayerOrder = r.ReadInt32();
							item.Age = r.ReadInt32(); item.Timer = r.ReadInt32(); item.Timer2 = r.ReadInt32(); item.CustomFloat = r.ReadSingle();
							if (version >= 5)
							{
								item.Faction = (ModGridFaction)r.ReadInt32(); item.Destructible = r.ReadBoolean(); item.TargetableByPlants = r.ReadBoolean(); item.TargetableByZombies = r.ReadBoolean(); item.BlocksZombieMovement = r.ReadBoolean(); item.BlocksPlantProjectiles = r.ReadBoolean(); item.BlocksZombieProjectiles = r.ReadBoolean(); item.Health = r.ReadInt32(); item.MaxHealth = r.ReadInt32(); item.HasCombatMetadata = true;
								if (version >= 6) item.ZombieInteractions = (ModGridZombieInteraction)r.ReadInt32();
							}
							result.ModGridItems.Add(item);
						}
						if (ms.Length - ms.Position < 4) throw new InvalidDataException("v4 MOD 段缺少 modCoinCount 块");
						int modCoinCount = r.ReadInt32();
						ValidateCount(modCoinCount, "modCoinCount");
						for (int i = 0; i < modCoinCount; i++)
						{
							SavedModCoinState item = new SavedModCoinState();
							item.DefinitionId = ReadString(r, ms);
							item.X = r.ReadSingle(); item.Y = r.ReadSingle(); item.VelocityX = r.ReadSingle(); item.VelocityY = r.ReadSingle();
							item.Width = r.ReadInt32(); item.Height = r.ReadInt32(); item.LayerOrder = r.ReadInt32();
							item.Age = r.ReadInt32(); item.Timer = r.ReadInt32(); item.Timer2 = r.ReadInt32(); item.CustomFloat = r.ReadSingle();
							item.UseDefaultMotion = r.ReadBoolean();
							result.ModCoins.Add(item);
						}
						if (ms.Length - ms.Position < 4) throw new InvalidDataException("v4 MOD 段缺少 gridAttributeCount 块");
						int gridAttrCount = r.ReadInt32();
						ValidateCount(gridAttrCount, "gridAttributeCount");
						for (int i = 0; i < gridAttrCount; i++)
						{
							ModGridAttributeSavedState item = new ModGridAttributeSavedState();
							item.AttributeId = ReadString(r, ms);
							int cellCount = r.ReadInt32();
							ValidateCount(cellCount, "gridAttributeCellCount");
							for (int c = 0; c < cellCount; c++)
							{
								ModGridAttributeCellState cell = new ModGridAttributeCellState();
								cell.X = r.ReadInt32(); cell.Y = r.ReadInt32(); cell.Value = r.ReadInt32();
								item.Cells.Add(cell);
							}
							int rowCount = r.ReadInt32();
							ValidateCount(rowCount, "gridAttributeRowCount");
							for (int c = 0; c < rowCount; c++)
							{
								ModGridAttributeRowState row = new ModGridAttributeRowState();
								row.Row = r.ReadInt32(); row.Value = r.ReadInt32();
								item.Rows.Add(row);
							}
							result.GridAttributes.Add(item);
						}
						result.AppliedMapId = ReadString(r, ms);
					}
					if (version >= FingerprintSectionVersion)
					{
						if (ms.Length - ms.Position < 8) throw new InvalidDataException("v7 MOD 段缺少内容指纹块");
						string fingerprintJson = ReadString(r, ms);
						string fingerprintHash = ReadString(r, ms);
						ModContentFingerprint fingerprint = ModSaveContentFingerprint.Deserialize(fingerprintJson);
						if (fingerprint != null)
						{
							if (!string.IsNullOrEmpty(fingerprintHash)) fingerprint.Hash = fingerprintHash;
							result.SavedFingerprint = fingerprint;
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
					if (!maps[0].TryGetValue(item.TypeId, out newSeed)) newSeed = item.TypeId;
					if (missingTypes[0].Contains(item.TypeId))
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
				var savedForms = new Dictionary<int, int>();
				var savedZombieDefs = new Dictionary<int, int>();
				foreach (var field in theData.SysItems)
				{
					if (field.FieldIndex == 4) savedForms[field.EntityId] = field.Value;
					else if (field.FieldIndex == 0) savedZombieDefs[field.EntityId] = field.Value;
				}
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
					if (savedForms.TryGetValue(plant.ModSaveId, out int savedForm)) plant.mModFormIndex = savedForm;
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
					// 原版僵尸记录没有自定义原型字段；在 ApplyLoaded 之前，以系统字段 0 为准（缺失时回退到僵尸当前的 mModZombieDefId）。
					if (!savedZombieDefs.TryGetValue(zombie.ModSaveId, out int oldDef)) oldDef = zombie.mModZombieDefId;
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
						int originalForm = item.Value;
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
								if (missingForms.TryGetValue(oldSeed, out mf) && mf.ContainsKey(originalForm)) item.Value = 0;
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
			List<List<Zombie>> rows = new List<List<Zombie>> { theBoard.mZombiesRow1, theBoard.mZombiesRow2, theBoard.mZombiesRow3, theBoard.mZombiesRow4, theBoard.mZombiesRow5, theBoard.mZombiesRow6, theBoard.mZombiesRow7, theBoard.mZombiesRow8 };
			try { theBoard.mZombies.Remove(theZombie); } catch { }
			for (int i = 0; i < rows.Count; i++)
			{
				if (rows[i] == null) continue;
				try { rows[i].RemoveAll(delegate(Zombie z) { return object.ReferenceEquals(z, theZombie); }); } catch { }
			}
			theZombie.mDead = true;
			// LoadFromFile 已经调用过 ZombieInitialize。这里只释放其视觉相关状态，
			// 不派发玩法层面的死亡、奖励或成就。
			try
			{
				ModArmorApi.ReleaseOrphanedReferencesOnReset(theZombie);
				theZombie.mApp?.RemoveReanimation(ref theZombie.mBodyReanimID);
				theZombie.mApp?.RemoveReanimation(ref theZombie.mMoweredReanimID);
				theZombie.mApp?.RemoveReanimation(ref theZombie.mSpecialHeadReanimID);
				theZombie.mApp?.RemoveReanimation(ref theZombie.mBossFireBallReanimID);
				theZombie.Dispose();
			}
			catch (Exception ex) { Log("淘汰僵尸时清理特效失败: " + ex.Message); }
		}

		internal static void ApplyLoaded(Board theBoard, ModSaveLoadedData theData)
		{
			if (theBoard == null || theData == null) return;
			try
			{
				ModLevelTraitsApi.RestoreCounters(theBoard, 0, 0);
				// 字段 4 采用稀疏写入：缺失该字段表示这是一只动态生成的僵尸。
				if (theBoard.mZombies != null)
					foreach (Zombie z in theBoard.mZombies) if (z != null) z.mModFromInitialWavePlan = false;
				Dictionary<int, ModSaveEntityRef> lookup = new Dictionary<int, ModSaveEntityRef>();
				// 缺失的定义会留下空位（其键不会写入查找表）；OnSpawn 也可能额外插入对象。
				RestoreRuntimeState(theBoard, theData, lookup);
				List<ModSaveEntityRef> entities = CollectEntities(theBoard, includeWorld: false);
				for (int i = 0; i < entities.Count; i++)
				{
					ModSaveEntityRef g = entities[i];
					if (g != null && !lookup.ContainsKey(g.KeyId)) lookup[g.KeyId] = g;
				}
				for (int i = 0; i < theData.BoardItems.Count; i++)
				{
					SavedBoardKv item = theData.BoardItems[i];
					if (item.Owner == "@core" && item.Key == "counters")
					{
						var fields = (item.Value ?? "").Split(',');
						if (fields.Length == 2 && int.TryParse(fields[0], out int k) && int.TryParse(fields[1], out int d))
							ModLevelTraitsApi.RestoreCounters(theBoard, k, d);
						continue;
					}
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
					// 注意：僵尸块 FieldIndex 0-4 与植物块 FieldIndex 4-8 在 4 处重叠，必须先按实体类型分派，
					// 再按索引解释；否则植物的 mModFormIndex(4) 会被误当僵尸的出怪计划标记。旧档植物索引 4-7 语义不变。
					Zombie zombie = target as Zombie;
					Plant plant = target as Plant;
					if (zombie != null)
					{
						switch (item.FieldIndex)
						{
							case 0:
								zombie.mModZombieDefId = item.Value;
								ModContentRegistry.ReapplyZombieTintFromArchetype(zombie);
								break;
							case 1: zombie.mModShootInterval = item.Value; break;
							case 2: zombie.mModShootCounter = item.Value; break;
							case 3: zombie.mModProjectileType = item.Value; break;
							case 4: zombie.mModFromInitialWavePlan = item.Value != 0; break;
							default: Log("未知僵尸系统条目 fieldIndex=" + item.FieldIndex + " entityId=" + item.EntityId + "（已跳过）"); break;
						}
					}
					else if (plant != null)
					{
						switch (item.FieldIndex)
						{
							case 4: plant.mModFormIndex = item.Value; break;
							case 5: plant.mModFormSwitchCooldown = item.Value; break;
							case 6: plant.mModFormSunCounter = item.Value; break;
							case 7: plant.mModFormAttackCounter = item.Value; break;
							case 8: plant.mModFormBaseMaxHealth = item.Value; break;
							default: Log("未知植物系统条目 fieldIndex=" + item.FieldIndex + " entityId=" + item.EntityId + "（已跳过）"); break;
						}
					}
					else
					{
						Log("系统条目类型不符（期望 Zombie/Plant）: entityId=" + item.EntityId + " field=" + item.FieldIndex + "（已跳过）");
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
				// 定义级动画轨道规则在读档恢复 mModZombieDefId / 形态后按当前定义重施加。
				ApplyLoadedTrackRules(theBoard);
				// 通用重动画外观 API 的运行时整对象/分轨道 Overlay 与 MultiplyTint 自动随实体 KV 入档，在此回放到新建/重置后的重动画。
				int restoredAppearances = ModAnimationRenderApi.RestoreSavedAppearances(theBoard);
				if (restoredAppearances > 0) Log("读档回放通用重动画外观 " + restoredAppearances + " 个实体");
			}
			catch (Exception ex)
			{
				Log("还原 MOD 数据异常（已忽略，读档继续）: " + ex.Message);
			}
		}

		private static float FiniteOr(float theValue, float theFallback)
		{
			return float.IsNaN(theValue) || float.IsInfinity(theValue) ? theFallback : theValue;
		}

		/// <summary>
		/// v4 还原：状态实例、格位属性、生效地图、自定义格位物品、自定义金币。
		/// 各处独立隔离：单个定义缺失/回调抛异常不会阻断其余记录与后面的 KV/防具还原。
		/// </summary>
		private static void RestoreRuntimeState(Board theBoard, ModSaveLoadedData theData, Dictionary<int, ModSaveEntityRef> lookup)
		{
			// 1) 状态实例：只重建当前仍注册且允许持久化的定义。
			try
			{
				int n = ModStatusRegistry.ImportBoardStatuses(theBoard, theData.StatusItems);
				if (n > 0) Log("读档还原状态实例 " + n + " 条");
			}
			catch (Exception ex) { Log("还原状态实例异常（已忽略）: " + ex.Message); }

			// 2) 自定义格位属性（单格 + 整行）。
			try
			{
				int n = ModGridApi.ImportBoardAttributes(theBoard, theData.GridAttributes);
				if (n > 0) Log("读档还原自定义格位属性 " + n + " 组");
			}
			catch (Exception ex) { Log("还原自定义格位属性异常（已忽略）: " + ex.Message); }

			// 3) 生效地图元数据（不改写原版存档已恢复的格子地形/背景）。
			try
			{
				if (!string.IsNullOrEmpty(theData.AppliedMapId)) ModMapRegistry.RestoreAppliedMap(theBoard, theData.AppliedMapId);
			}
			catch (Exception ex) { Log("还原生效地图异常（已忽略）: " + ex.Message); }

			// 4) 自定义格位物品：按稳定命名空间 Id 重新生成，再恢复全部业务字段（不在存档里的 Data 由 OnSpawn 初始化）。
			if (theData.ModGridItems != null)
			{
				for (int i = 0; i < theData.ModGridItems.Count; i++)
				{
					SavedModGridItemState s = theData.ModGridItems[i];
					if (s == null || string.IsNullOrEmpty(s.DefinitionId)) continue;
					try
					{
						ModGridItem item = ModGridItemApi.Spawn(theBoard, s.DefinitionId, s.GridX, s.GridY);
						if (item == null) { Log("还原自定义格位物品跳过：定义未注册或已停用 " + s.DefinitionId); continue; }
						if (!item.IsDead && item.IsValid)
						{
							lookup[GridSaveKey - i] = new ModSaveEntityRef { Target = item, KeyId = GridSaveKey - i, Data = item.mModData };
							item.GridX = s.GridX; item.GridY = s.GridY;
							item.X = FiniteOr(s.X, item.X); item.Y = FiniteOr(s.Y, item.Y);
							item.Width = Math.Max(0, s.Width); item.Height = Math.Max(0, s.Height);
							item.LayerOrder = s.LayerOrder;
							item.Age = Math.Max(0, s.Age); item.Timer = s.Timer; item.Timer2 = s.Timer2;
							item.CustomFloat = FiniteOr(s.CustomFloat, 0f);
							if (s.HasCombatMetadata)
							{
								item.Faction = s.Faction; item.Destructible = s.Destructible; item.TargetableByPlants = s.TargetableByPlants; item.TargetableByZombies = s.TargetableByZombies; item.BlocksZombieMovement = s.BlocksZombieMovement; item.BlocksPlantProjectiles = s.BlocksPlantProjectiles; item.BlocksZombieProjectiles = s.BlocksZombieProjectiles; item.ZombieInteractions = s.ZombieInteractions; item.Health = Math.Max(0, s.Health); item.MaxHealth = Math.Max(1, s.MaxHealth);
							}
						}
						else Log("还原自定义格位物品时 OnSpawn 将其移除: " + s.DefinitionId);
					}
					catch (Exception ex) { Log("还原自定义格位物品异常（已跳过 " + s.DefinitionId + "）: " + ex.Message); }
				}
			}

			// 5) 自定义金币/阳光投影：按稳定命名空间 Id 重新生成并恢复运动/业务字段。
			if (theData.ModCoins != null)
			{
				for (int i = 0; i < theData.ModCoins.Count; i++)
				{
					SavedModCoinState s = theData.ModCoins[i];
					if (s == null || string.IsNullOrEmpty(s.DefinitionId)) continue;
					try
					{
						ModCoin coin = ModCoinApi.Spawn(theBoard, s.DefinitionId, FiniteOr(s.X, 0f), FiniteOr(s.Y, 0f), FiniteOr(s.VelocityX, 0f), FiniteOr(s.VelocityY, 0f));
						if (coin == null) { Log("还原自定义金币跳过：定义未注册或已停用 " + s.DefinitionId); continue; }
						if (!coin.IsDead && coin.IsValid)
						{
							lookup[CoinSaveKey - i] = new ModSaveEntityRef { Target = coin, KeyId = CoinSaveKey - i, Data = coin.mModData };
							coin.X = FiniteOr(s.X, coin.X); coin.Y = FiniteOr(s.Y, coin.Y);
							coin.VelocityX = FiniteOr(s.VelocityX, 0f); coin.VelocityY = FiniteOr(s.VelocityY, 0f);
							coin.Width = Math.Max(1, s.Width); coin.Height = Math.Max(1, s.Height);
							coin.LayerOrder = s.LayerOrder;
							coin.Age = Math.Max(0, s.Age); coin.Timer = s.Timer; coin.Timer2 = s.Timer2;
							coin.CustomFloat = FiniteOr(s.CustomFloat, 0f);
							coin.UseDefaultMotion = s.UseDefaultMotion;
						}
						else Log("还原自定义金币时 OnSpawn 将其移除: " + s.DefinitionId);
					}
					catch (Exception ex) { Log("还原自定义金币异常（已跳过 " + s.DefinitionId + "）: " + ex.Message); }
				}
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
		internal static Action CaptureOwnerData(string owner)
		{
			return CaptureOwnerData((Sexy.GlobalStaticVars.gLawnApp as LawnApp)?.mBoard, owner);
		}

		internal static Action CaptureOwnerData(Board board, string owner)
		{
			if (board == null) return delegate { };
			var copies = new Dictionary<object, Dictionary<string, string>>();
			void Capture(object carrier, Dictionary<string, Dictionary<string, string>> store)
			{
				if (store != null && store.TryGetValue(owner, out var data) && data != null)
					copies[carrier] = new Dictionary<string, string>(data, data.Comparer);
			}
			Capture(board, board.mModData);
			foreach (var entity in CollectEntities(board)) Capture(entity.Target, entity.Data);
			return delegate
			{
				PurgeOwner(board, owner);
				foreach (var pair in copies)
				{
					var store = ReferenceEquals(pair.Key, board) ? board.mModData :
						GetEntityStore(pair.Key, true, out _, out _);
					if (store != null) store[owner] = new Dictionary<string, string>(pair.Value, pair.Value.Comparer);
				}
			};
		}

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
