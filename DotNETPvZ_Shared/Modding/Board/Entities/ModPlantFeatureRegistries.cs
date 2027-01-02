// ============================================================================
// MOD 植物特性注册表合集：植物属性、植物变身、植物交互豁免、卡槽数值、阳光数值、三叶草增强。
// 各注册表保持独立类型与独立 owner/优先级/清理语义；本文件仅做物理合并，便于集中维护。
// ============================================================================

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Sexy.TodLib;

// ============================================================================
// 源文件：ModPlantStatsRegistry.cs
// ============================================================================
// ============================================================================
// MOD 植物属性覆盖注册表（血量 / 生产间隔 / 阳光掉落形态 / 多币种生产 / 齐射发数）
// * 与 ModSeedPacketStatsRegistry（卡槽数值）、ModSeedPacketStyleRegistry（卡槽样式）同约定：
//   owner 作用域、owner:local Id 规范化、Priority 降序/同优先级后注册胜、按 owner 清理。
// * 缝1（初始化）：Plant.PlantInitialize 末尾（mPlantMaxHealth = mPlantHealth 之前），
//   Health 覆盖 mPlantHealth（最大血量同步为同值）、LaunchRate 覆盖 mLaunchRate；
//   覆盖优先于原版全部特殊分支（如 Big Time 模式血量翻倍）。
// * 缝2（生产）：Plant.UpdateProductionPlant — 某卡种设置了 SunCoinType / SunCoinTypes 时，
//   其整个基础掉落链被替换为 币种 × SunDropCount（默认 1）；
//   PlantProducedSun 事件的 BonusSunDrops 追加掉落与 Big Time 模式附加仍叠加在其上。
// * 未注册任何覆盖时两条热路径以单个 bool（HasAny）短路，行为与原版完全等价。
// * 单位与原版一致：Health 即 mPlantHealth/mPlantMaxHealth 的充能计数；LaunchRate 同
//   PlantDefinition.mLaunchRate（100 ≈ 1 秒；原版向日葵 2500 ≈ 25 秒）。
// * SunCoinType 取 CoinType 枚举值：除 COIN_NONE 哨兵外的所有 CoinType 均合法（含阳光币、金币、植物卡片/种子包、礼物等）；
//   SunCoinTypes 可提供多个候选币种（每次掉落按 SunCoinWeights 或等概率随机选一种；与 SunCoinType 同时设置时以列表为准）；
//   SunCoinType 与 SunCoinTypes 均未设置时生产覆盖对该卡种不生效（避免原版默认币种语义歧义），
//   Health / LaunchRate 仍生效；SunDropCount 仅在 SunCoinType 设置时有意义。
// * FirstProductionIntervalMin/Max 覆盖初始 mLaunchCounter（首次产出倒计时）；ProductionIntervalMin/Max
//   覆盖每次产出后的 mLaunchCounter（后续产出间隔）；单位同 mLaunchCounter（100 ≈ 1 秒）。单边设置时双边取同值。
// * VolleyShots 覆盖动画驱动多发植物（当前接入机枪射手）一次齐射发射的弹丸数；null 沿用原版（机枪 4 发）。
// * Imitater 卡在 ImitaterMorph 后转为被模仿植物类型；注册表按生效 mSeedType 匹配（模仿者初始阶段仍为 SEED_IMITATER）。
//   自定义植物种子值同样支持。
// * 同一卡种多条注册时仅胜出条目生效（null 字段不跨条目合并）——
//   想覆盖同一植物的多项属性请在一条注册里填全字段。
// * 植物血量/间隔随植物存档序列化：覆盖在生成时生效，存档读档后恢复存档值（不重复覆盖）。
// ============================================================================

namespace Lawn.Modding
{
	/// <summary>
	/// 一条植物属性覆盖注册项。Id 注册前是本地名，Register 返回后是 owner:local。
	/// Health / LaunchRate / SunCoinType / SunCoinTypes / 生产间隔 / VolleyShots 至少提供一项；为 null 的项不覆盖、保持原版。
	/// 注册后修改定义对象的字段不会改变已生效覆盖，更新请重新 Register。
	/// </summary>
	public sealed class ModPlantStatsOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标原始卡种（SeedType 枚举值，含自定义植物种子）。Imitater 卡按被模仿卡种匹配（PlantInitialize 已解析）。</summary>
		public int SeedType = -1;
		/// <summary>血量覆盖：初始化时写入 mPlantHealth，mPlantMaxHealth 同步为同值；null 表示不覆盖。负值拒绝。</summary>
		public int? Health;
		/// <summary>生产/攻击间隔覆盖（写入 mLaunchRate，同 PlantDefinition.mLaunchRate 单位）；null 表示不覆盖。负值拒绝。</summary>
		public int? LaunchRate;
		/// <summary>掉落币种覆盖（CoinType 枚举值，除 COIN_NONE 哨兵外的所有类型，含金币/植物卡片/种子包/礼物等）；设置后替换该植物整个基础掉落链。null 表示生产覆盖不生效。</summary>
		public int? SunCoinType;
		/// <summary>候选掉落币种列表（每项均为除 COIN_NONE 外的合法 CoinType）；设置后优先于 SunCoinType，每次掉落随机选一种。null 或空表示不启用列表。</summary>
		public int[] SunCoinTypes;
		/// <summary>候选币种权重（须与 SunCoinTypes 等长且每项 > 0）；null 表示等概率。仅在 SunCoinTypes 设置时有意义。</summary>
		public int[] SunCoinWeights;
		/// <summary>每次生产的基础掉落个数（须 >= 1；未设置时缺省为 1）；仅在 SunCoinType / SunCoinTypes 设置时有意义。非正值拒绝。</summary>
		public int? SunDropCount;
		/// <summary>首次产出倒计时下限（初始化时写入 mLaunchCounter）；null 表示不覆盖。须 >= 0；单边设置时双边取同值。</summary>
		public int? FirstProductionIntervalMin;
		/// <summary>首次产出倒计时上限；null 表示不覆盖。须 >= 0 且 >= 下限（若同时设置）。</summary>
		public int? FirstProductionIntervalMax;
		/// <summary>后续产出间隔下限（每次产出后写入 mLaunchCounter）；null 表示不覆盖。须 >= 0；单边设置时双边取同值。</summary>
		public int? ProductionIntervalMin;
		/// <summary>后续产出间隔上限；null 表示不覆盖。须 >= 0 且 >= 下限（若同时设置）。</summary>
		public int? ProductionIntervalMax;
		/// <summary>每次齐射弹丸数（1~64；当前仅机枪射手等动画驱动多发植物接入）；null 沿用原版。</summary>
		public int? VolleyShots;
		/// <summary>额外发射时机（mLaunchCounter 等于该值且 &gt;0 时追加一次同目标射击）；0 = 关闭额外发射；null = 原版（猫尾草 50、双发/裂荚 25）。须 &gt;= 0。</summary>
		public int? ExtraShotAtLaunchCounter;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModPlantStatsRegistry
	{
		private sealed class Entry
		{
			public ModPlantStatsOverride Definition;
			public int SeedType;
			public int? Health;
			public int? LaunchRate;
			public int? SunCoinType;
			public int[] SunCoinTypes;
			public int[] SunCoinWeights;
			public int? SunDropCount;
			public int? FirstProdMin;
			public int? FirstProdMax;
			public int? ProdMin;
			public int? ProdMax;
			public int? VolleyShots;
			public int? ExtraShotAtLaunchCounter;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		// 卡种 → 胜出条目；仅在注册变化时重建并整体替换（volatile 写），读路径无锁。
		private static volatile Dictionary<int, Entry> sBySeed = new Dictionary<int, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册覆盖；原版缝（Plant 初始化 / UpdateProductionPlant）以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>
		/// 注册或覆盖一条植物属性。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 本地名只能属于调用方 MOD（不能用别人的 owner 前缀）。
		/// 校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPlantStatsOverride Register(ModPlantStatsOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Plant stats override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Plant stats override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Plant stats override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Plant stats override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.SeedType < 0) throw new ArgumentException("SeedType cannot be negative", "theOverride");
			if (theOverride.Health.HasValue && theOverride.Health.Value < 0) throw new ArgumentException("Health cannot be negative", "theOverride");
			if (theOverride.LaunchRate.HasValue && theOverride.LaunchRate.Value < 0) throw new ArgumentException("LaunchRate cannot be negative", "theOverride");
			if (theOverride.SunCoinType.HasValue && !IsValidCoinType(theOverride.SunCoinType.Value))
				throw new ArgumentException("SunCoinType must be a valid CoinType value other than COIN_NONE", "theOverride");
			if (theOverride.SunCoinTypes != null)
			{
				if (theOverride.SunCoinTypes.Length == 0)
					throw new ArgumentException("SunCoinTypes cannot be empty when set", "theOverride");
				for (int i = 0; i < theOverride.SunCoinTypes.Length; i++)
					if (!IsValidCoinType(theOverride.SunCoinTypes[i]))
						throw new ArgumentException("SunCoinTypes contains an invalid CoinType value or COIN_NONE", "theOverride");
			}
			if (theOverride.SunCoinWeights != null)
			{
				if (theOverride.SunCoinTypes == null)
					throw new ArgumentException("SunCoinWeights requires SunCoinTypes", "theOverride");
				if (theOverride.SunCoinWeights.Length != theOverride.SunCoinTypes.Length)
					throw new ArgumentException("SunCoinWeights length must match SunCoinTypes", "theOverride");
				for (int i = 0; i < theOverride.SunCoinWeights.Length; i++)
					if (theOverride.SunCoinWeights[i] <= 0)
						throw new ArgumentException("SunCoinWeights entries must be positive", "theOverride");
			}
			if (theOverride.SunDropCount.HasValue)
			{
				if (!theOverride.SunCoinType.HasValue && theOverride.SunCoinTypes == null) throw new ArgumentException("SunDropCount requires SunCoinType or SunCoinTypes", "theOverride");
				if (theOverride.SunDropCount.Value <= 0) throw new ArgumentException("SunDropCount must be positive", "theOverride");
			}
			ValidateIntervalPair(theOverride.FirstProductionIntervalMin, theOverride.FirstProductionIntervalMax, "FirstProductionInterval", "theOverride");
			ValidateIntervalPair(theOverride.ProductionIntervalMin, theOverride.ProductionIntervalMax, "ProductionInterval", "theOverride");
			if (theOverride.VolleyShots.HasValue && (theOverride.VolleyShots.Value <= 0 || theOverride.VolleyShots.Value > 64))
				throw new ArgumentException("VolleyShots must be in [1, 64]", "theOverride");
			if (theOverride.ExtraShotAtLaunchCounter.HasValue && theOverride.ExtraShotAtLaunchCounter.Value < 0)
				throw new ArgumentException("ExtraShotAtLaunchCounter cannot be negative", "theOverride");
			if (!theOverride.Health.HasValue && !theOverride.LaunchRate.HasValue
				&& !theOverride.SunCoinType.HasValue && theOverride.SunCoinTypes == null
				&& !theOverride.FirstProductionIntervalMin.HasValue && !theOverride.FirstProductionIntervalMax.HasValue
				&& !theOverride.ProductionIntervalMin.HasValue && !theOverride.ProductionIntervalMax.HasValue
				&& !theOverride.VolleyShots.HasValue && !theOverride.ExtraShotAtLaunchCounter.HasValue)
				throw new ArgumentException("At least one of Health / LaunchRate / SunCoinType / SunCoinTypes / production intervals / VolleyShots must be provided", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.SeedType = theOverride.SeedType;
			entry.Health = theOverride.Health;
			entry.LaunchRate = theOverride.LaunchRate;
			entry.SunCoinType = theOverride.SunCoinType;
			if (theOverride.SunCoinTypes != null)
			{
				entry.SunCoinTypes = (int[])theOverride.SunCoinTypes.Clone();
				entry.SunCoinWeights = theOverride.SunCoinWeights != null ? (int[])theOverride.SunCoinWeights.Clone() : null;
			}
			else if (theOverride.SunCoinType.HasValue)
			{
				entry.SunCoinTypes = new int[] { theOverride.SunCoinType.Value };
			}
			entry.SunDropCount = theOverride.SunDropCount;
			entry.FirstProdMin = theOverride.FirstProductionIntervalMin;
			entry.FirstProdMax = theOverride.FirstProductionIntervalMax;
			entry.ProdMin = theOverride.ProductionIntervalMin;
			entry.ProdMax = theOverride.ProductionIntervalMax;
			entry.VolleyShots = theOverride.VolleyShots;
			entry.ExtraShotAtLaunchCounter = theOverride.ExtraShotAtLaunchCounter;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				// 一个定义实例只视为一条活动注册：先移除所有仍指向该实例的旧键，
				// 避免同一对象换 Id 重新注册后留下重复项。
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("PlantStats", "registered " + normalizedId + " (seed " + entry.SeedType + ", priority " + entry.Priority + ")");
			return theOverride;
		}

		// 重建 卡种→胜出条目 快照（Priority 降序、同优先级注册顺序降序）并更新 HasAny。仅在 sLock 内调用。
		private static void RebuildSnapshotLocked()
		{
			List<Entry> all = new List<Entry>(sById.Values);
			all.Sort(delegate(Entry a, Entry b)
			{
				int byPriority = b.Priority.CompareTo(a.Priority);
				return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
			});
			Dictionary<int, Entry> next = new Dictionary<int, Entry>();
			for (int i = 0; i < all.Count; i++)
			{
				Entry entry = all[i];
				if (!entry.Definition.IsActive) continue;
				if (!next.ContainsKey(entry.SeedType)) next[entry.SeedType] = entry;
			}
			sBySeed = next;
			sHasAny = sById.Count > 0;
		}

		private static bool TryGetEntry(int theSeedType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			Dictionary<int, Entry> snapshot = sBySeed;
			return snapshot.TryGetValue(theSeedType, out theEntry);
		}

		/// <summary>初始化缝：把 Health / LaunchRate 覆盖应用到正在初始化的植物（Plant.PlantInitialize 在 mPlantMaxHealth 同步前调用）。</summary>
		internal static void ApplyInitStats(Plant thePlant)
		{
			if (thePlant == null) return;
			Entry entry;
			if (!TryGetEntry((int)thePlant.mSeedType, out entry)) return;
			if (entry.Health.HasValue) thePlant.mPlantHealth = entry.Health.Value;
			if (entry.LaunchRate.HasValue)
			{
				thePlant.mLaunchRate = entry.LaunchRate.Value;
				// 初始化流程在 ApplyInitStats 之前已用原版 mLaunchRate 播种 mLaunchCounter；
				// 覆盖后按新间隔重新播种，避免首轮生产/攻击仍按原版间隔。
				if (thePlant.mLaunchRate > 0)
				{
					if (thePlant.MakesSun()) thePlant.mLaunchCounter = TodCommon.RandRangeInt(300, thePlant.mLaunchRate / 2);
					else thePlant.mLaunchCounter = TodCommon.RandRangeInt(0, thePlant.mLaunchRate);
				}
				else
				{
					thePlant.mLaunchCounter = 0;
				}
			}
		}

		private static bool IsValidCoinType(int theCoinType)
		{
			return theCoinType > (int)CoinType.COIN_NONE && theCoinType < Enum.GetValues(typeof(CoinType)).Length;
		}

		private static void ValidateIntervalPair(int? theMin, int? theMax, string theName, string theParamName)
		{
			if (theMin.HasValue && theMin.Value < 0) throw new ArgumentException(theName + "Min cannot be negative", theParamName);
			if (theMax.HasValue && theMax.Value < 0) throw new ArgumentException(theName + "Max cannot be negative", theParamName);
			if (theMin.HasValue && theMax.HasValue && theMin.Value > theMax.Value)
				throw new ArgumentException(theName + "Min cannot exceed " + theName + "Max", theParamName);
		}

		private static void ResolveInterval(int? theMin, int? theMax, out int theResolvedMin, out int theResolvedMax)
		{
			theResolvedMin = theMin.HasValue ? theMin.Value : theMax.Value;
			theResolvedMax = theMax.HasValue ? theMax.Value : theMin.Value;
		}

		/// <summary>初始化缝（首次产出倒计时）：用 FirstProductionIntervalMin/Max 覆盖初始 mLaunchCounter；未注册时保持原版/LaunchRate 重播种结果。</summary>
		internal static void ApplyInitProductionCounter(Plant thePlant)
		{
			if (thePlant == null || !sHasAny) return;
			Entry entry;
			if (!TryGetEntry((int)thePlant.mSeedType, out entry)) return;
			if (!entry.FirstProdMin.HasValue && !entry.FirstProdMax.HasValue) return;
			int min, max;
			ResolveInterval(entry.FirstProdMin, entry.FirstProdMax, out min, out max);
			thePlant.mLaunchCounter = TodCommon.RandRangeInt(min, max);
		}

		/// <summary>生产缝（后续间隔）：每次产出后按 ProductionIntervalMin/Max 重置 mLaunchCounter；未注册时保持原版重播种结果。</summary>
		internal static void ApplyPostProductionCounter(Plant thePlant)
		{
			if (thePlant == null || !sHasAny) return;
			Entry entry;
			if (!TryGetEntry((int)thePlant.mSeedType, out entry)) return;
			if (!entry.ProdMin.HasValue && !entry.ProdMax.HasValue) return;
			int min, max;
			ResolveInterval(entry.ProdMin, entry.ProdMax, out min, out max);
			thePlant.mLaunchCounter = TodCommon.RandRangeInt(min, max);
		}

		/// <summary>生产缝：查询植物的基础掉落计划（候选币种快照 / 权重快照 / 掉落个数）；未设置生产覆盖时返回 false。</summary>
		internal static bool TryGetSunDropPlan(Plant thePlant, out int[] theCoinTypes, out int[] theWeights, out int theDropCount)
		{
			theCoinTypes = null;
			theWeights = null;
			theDropCount = 0;
			if (thePlant == null) return false;
			Entry entry;
			if (!TryGetEntry((int)thePlant.mSeedType, out entry)) return false;
			if (entry.SunCoinTypes == null || entry.SunCoinTypes.Length == 0) return false;
			theCoinTypes = entry.SunCoinTypes;
			theWeights = entry.SunCoinWeights;
			theDropCount = entry.SunDropCount.HasValue ? Math.Max(1, entry.SunDropCount.Value) : 1;
			return true;
		}

		/// <summary>从候选币种中按权重（null 等概率）随机选一种；供生产缝逐颗掉落调用。使用逻辑随机流（RandomNumbers）。</summary>
		internal static int PickSunCoin(int[] theCoinTypes, int[] theWeights)
		{
			if (theCoinTypes == null || theCoinTypes.Length == 0) return (int)CoinType.COIN_SUN;
			if (theCoinTypes.Length == 1 || theWeights == null || theWeights.Length != theCoinTypes.Length)
				return theCoinTypes[RandomNumbers.NextNumber(theCoinTypes.Length)];
			int total = 0;
			for (int i = 0; i < theWeights.Length; i++) total += Math.Max(1, theWeights[i]);
			int roll = RandomNumbers.NextNumber(total);
			for (int i = 0; i < theWeights.Length; i++)
			{
				roll -= Math.Max(1, theWeights[i]);
				if (roll < 0) return theCoinTypes[i];
			}
			return theCoinTypes[theCoinTypes.Length - 1];
		}

		/// <summary>
		/// 齐射缝（当前接入机枪射手）：按 VolleyShots 决定 mShootingCounter 在哪些 tick 发射。
		/// 未注册 / 4 发沿用原版 tick（18/35/51/68）；其他发数在 18~98 间均匀分布；单发在 18。
		/// </summary>
		internal static bool ShouldFireVolleyShot(Plant thePlant, int theShootingCounter)
		{
			int shots = 4;
			if (thePlant != null)
			{
				Entry entry;
				if (TryGetEntry((int)thePlant.mSeedType, out entry) && entry.VolleyShots.HasValue)
					shots = entry.VolleyShots.Value;
			}
			if (shots == 4)
				return theShootingCounter == 18 || theShootingCounter == 35 || theShootingCounter == 51 || theShootingCounter == 68;
			if (shots <= 1) return theShootingCounter == 18;
			for (int i = 0; i < shots; i++)
			{
				// 用 floor 保证 1..64 发时 tick 严格递增不重复（80/(shots-1) >= 80/63 > 1）。
				int tick = 18 + (int)Math.Floor((double)i * 80.0 / (shots - 1));
				if (theShootingCounter == tick) return true;
			}
			return false;
		}

		/// <summary>
		/// 额外发射缝（当前接入猫尾草二连发/双发/裂荚）：返回 true 表示该卡种覆盖了额外发射时机；
		/// theCounter &gt; 0 时在 mLaunchCounter == theCounter 追加一次同目标射击，0 表示关闭额外发射。
		/// 未注册覆盖时返回 false，由引擎走原版时机（猫尾草 50、双发/裂荚 25）。
		/// </summary>
		internal static bool TryGetExtraShotCounter(Plant thePlant, out int theCounter)
		{
			theCounter = 0;
			if (thePlant == null || !sHasAny) return false;
			Entry entry;
			if (!TryGetEntry((int)thePlant.mSeedType, out entry) || !entry.ExtraShotAtLaunchCounter.HasValue) return false;
			theCounter = entry.ExtraShotAtLaunchCounter.Value;
			return true;
		}

		/// <summary>生产缝：查询植物的基础掉落覆盖（单币种便捷接口；多币种时随机选一种）；未设置生产覆盖时返回 false。</summary>
		internal static bool TryGetSunDrop(Plant thePlant, out CoinType theCoinType, out int theDropCount)
		{
			theCoinType = CoinType.COIN_SUN;
			theDropCount = 0;
			int[] types;
			int[] weights;
			if (!TryGetSunDropPlan(thePlant, out types, out weights, out theDropCount)) return false;
			theCoinType = (CoinType)PickSunCoin(types, weights);
			return true;
		}

		/// <summary>查询某卡种的属性覆盖；无覆盖返回 false。</summary>
		public static bool TryGetHealth(int theSeedType, out int theHealth)
		{
			theHealth = 0;
			Entry entry;
			if (!TryGetEntry(theSeedType, out entry)) return false;
			if (!entry.Health.HasValue) return false;
			theHealth = entry.Health.Value;
			return true;
		}

		/// <summary>查询某卡种的覆盖定义（胜出条目）；无覆盖返回 null。</summary>
		public static ModPlantStatsOverride GetEffectiveOverride(int theSeedType)
		{
			Entry entry;
			if (!TryGetEntry(theSeedType, out entry)) return null;
			return entry.Definition;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPlantStatsOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModPlantStatsOverride GetOverrideCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return null;
			return entry.Definition;
		}

		private static bool TryFindById(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theId)) return false;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			lock (sLock)
			{
				return sById.TryGetValue(key, out theEntry);
			}
		}

		/// <summary>返回全部活动注册定义的副本（按卡种、Id 排序）。</summary>
		public static List<ModPlantStatsOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModPlantStatsOverride> all = new List<ModPlantStatsOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModPlantStatsOverride a, ModPlantStatsOverride b)
				{
					int bySeed = a.SeedType.CompareTo(b.SeedType);
					return bySeed != 0 ? bySeed : string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条覆盖（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string overrideId)
		{
			return UnregisterCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return false;
			// 只允许注销调用方自己的注册；显式传入 "其他owner:local" 不能越权删除。
			if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
			string key = entry.Definition.Id;
			lock (sLock)
			{
				// 复核键仍指向同一定义（可能已被同 Id 新注册替换）。
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("PlantStats", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部覆盖（引擎热重载/卸载清理用）；返回移除条数。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("PlantStats", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}
}

// ============================================================================
// 源文件：ModPlantTransformRegistry.cs
// ============================================================================
// ============================================================================
// MOD 植物变身注册表（残血阈值 → 变身目标卡种）
// * 与 ModPlantStatsRegistry（植物属性）、ModSeedPacketStatsRegistry（卡槽数值）同约定：
//   owner 作用域、owner:local Id 规范化、Priority 降序/同优先级后注册胜、按 owner 清理。
// * 缝（统一伤害管道）：ModPlantDamageApi.Apply 扣血并写入 HealthAfter 之后——植物当前卡种
//   有注册且实际血量 ≤ HealthThreshold 且 > 0 时执行变身：写 mSeedType = TransformToSeedType、
//   mState 重置为 STATE_NOTREADY。游戏内全部掉血（僵尸啃食/子弹命中/状态 DoT/特殊伤害）
//   都走该管道（见 ModPlantDamageApi 头注释），因此缝是精确的：把血量打到阈值以下的
//   第一次伤害即触发；秒杀类交互（巨人砸毁/载具碾压的 SquishAllInSquare）不扣血、不触发。
// * 植物核心类型（Lawn.Plant）为 internal，外部 MOD 无法自行读写 mSeedType/mPlantHealth，
//   故检测与变身都必须在引擎缝内完成；MOD 只注册数据（与其余注册表同形态）。
// * 变身后卡种不再是源卡种，规则天然一次性；引擎每 tick 分派从下一 tick 起按新 mSeedType
//   进入目标卡种的状态机分支（如 SEED_SQUASH → UpdateSquash 完整序列：索敌/判定框/
//   1800 伤害/升空弧线/震屏尘土音效/死亡），MOD 零序列代码。
// * 变身只改行为分派与判定框/伤害标志（均随 mSeedType）；不改主体 reanim、卡槽与存档——
//   植物外观保持源卡种（目标卡种的动画轨道缺失时 PlayBodyReanim 经 FindTrackIndex
//   安全回退默认层，不抛异常）；需要外观变化时 MOD 另用 ModEntityAnimationApi 换动画。
// * 未注册任何规则时伤害缝以单个 bool（HasAny）短路，行为与原版完全等价。
// * 触发条件默认为阈值：HealthThreshold 必须 > 0（0 < 实际血量 ≤ 阈值）；
//   可改用自定义谓词 ShouldTransform 替代（每次掉血事件评估一次，返回 true 触发；
//   异常隔离、记录日志并视为"不触发"）。
// * 变身动作默认为"写 mSeedType = TransformToSeedType + 重置 STATE_NOTREADY"；
//   可挂自定义回调 OnTransform（默认动作之前调用）：ctx.Cancel 可否决本次变身、
//   ctx.TargetSeedType 可覆盖目标、ctx.ResetToNotReady 可关闭状态重置；
//   异常隔离（记录日志，默认动作仍执行）。谓词与回调均在规则 owner 的 ModContext 下调用。
// * SeedType / TransformToSeedType 均支持自定义植物种子值（目标侧须是引擎可分派的植物类型）。
// * 同一卡种多条注册时仅胜出条目生效（字段不跨条目合并）。
// * 典型用途：高坚果注册 阈值300 → SEED_SQUASH，残血时调用倭瓜碾压代码与动画。
// ============================================================================

namespace Lawn.Modding
{
	/// <summary>
	/// 一条植物变身规则注册项。Id 注册前是本地名，Register 返回后是 owner:local。
	/// SeedType / TransformToSeedType 必填；触发条件为 HealthThreshold（&gt;0）或自定义谓词 ShouldTransform 二者其一。
	/// 注册后修改定义对象的字段不会改变已生效规则（含委托字段，注册时已缓存），更新请重新 Register。
	/// </summary>
	public sealed class ModPlantTransformOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>触发源卡种（SeedType 枚举值，含自定义植物种子）。Imitater 按生效 mSeedType 匹配。</summary>
		public int SeedType = -1;
		/// <summary>变身目标卡种（写入 mSeedType；须是引擎可分派的植物类型，支持自定义种子值）。</summary>
		public int TransformToSeedType = -1;
		/// <summary>触发阈值（默认触发条件）：实际血量 ≤ 该值且 > 0 时变身。必须 > 0；设置 ShouldTransform 后该条件被谓词替代。</summary>
		public int HealthThreshold = -1;
		/// <summary>自定义触发谓词（可选）。设置后替代 HealthThreshold 条件：伤害管道缝每次掉血事件评估一次，
		/// 返回 true 触发变身。谓词只在掉血缝评估（不做 per-tick/生成事件触发）；异常隔离（视为不触发）。
		/// 在规则 owner 的 ModContext 下调用。</summary>
		public Func<ModPlantTransformContext, bool> ShouldTransform;
		/// <summary>自定义变身回调（可选）。规则命中（含谓词触发）后、默认变身动作之前调用：
		/// ctx.Cancel 可否决本次变身、ctx.TargetSeedType 可覆盖目标卡种、ctx.ResetToNotReady 可关闭状态重置；
		/// 异常隔离（记录日志，默认动作仍执行）。在规则 owner 的 ModContext 下调用；
		/// 回调内可用 ModEntityAnimationApi（object 门面）换外观/附件。</summary>
		public Action<ModPlantTransformContext> OnTransform;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	/// <summary>
	/// 一次植物变身评估的上下文。只读快照由引擎在伤害管道缝填充；可写字段在 OnTransform
	/// 回调返回后由引擎生效（TargetSeedType / ResetToNotReady；Cancel 否决默认变身动作）。
	/// Plant 为 Lawn.Plant 实例（internal 类型）：字段级访问请用反射或引擎公开门面
	/// （如 ModEntityAnimationApi.SetBodyAnimation / PlayEntityAnimation 均接受 object）。
	/// </summary>
	public sealed class ModPlantTransformContext
	{
		/// <summary>被变身的植物实体（Lawn.Plant）。</summary>
		public object Plant;
		/// <summary>触发本次评估的规则注册项。</summary>
		public ModPlantTransformOverride Rule;
		/// <summary>当前血量（本次伤害结算后）。</summary>
		public int Health;
		/// <summary>本次伤害前的血量；不可用时为 0（headless 直接调用 TryTransform）。</summary>
		public int HealthBefore;
		/// <summary>本次命中的伤害值；不可用时为 0（headless 直接调用 TryTransform）。</summary>
		public int LastDamage;
		/// <summary>当前卡种（规则源卡种）。</summary>
		public int SeedType;
		/// <summary>否决本次变身（默认动作不执行，植物保持当前卡种/状态）。</summary>
		public bool Cancel;
		/// <summary>变身目标卡种；默认规则 TransformToSeedType，回调可覆盖（负值回退规则目标）。</summary>
		public int TargetSeedType = -1;
		/// <summary>是否重置 mState 为 STATE_NOTREADY（默认 true）；false 保持当前状态。</summary>
		public bool ResetToNotReady = true;
	}

	public static class ModPlantTransformRegistry
	{
		private sealed class Entry
		{
			public ModPlantTransformOverride Definition;
			public int SeedType;
			public int TransformToSeedType;
			public int HealthThreshold;
			public Func<ModPlantTransformContext, bool> ShouldTransform;
			public Action<ModPlantTransformContext> OnTransform;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		// 卡种 → 胜出条目；仅在注册变化时重建并整体替换（volatile 写），读路径无锁。
		private static volatile Dictionary<int, Entry> sBySeed = new Dictionary<int, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册规则；伤害管道缝以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>
		/// 注册或覆盖一条植物变身规则。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 本地名只能属于调用方 MOD（不能用别人的 owner 前缀）。
		/// 校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPlantTransformOverride Register(ModPlantTransformOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Plant transform override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Plant transform override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Plant transform override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Plant transform override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.SeedType < 0) throw new ArgumentException("SeedType cannot be negative", "theOverride");
			if (theOverride.TransformToSeedType < 0) throw new ArgumentException("TransformToSeedType cannot be negative", "theOverride");
			if (!Plant.IsValidPlantSeedType((SeedType)theOverride.TransformToSeedType))
				throw new ArgumentException("TransformToSeedType must be a valid registered plant seed type", "theOverride");
			if (theOverride.SeedType == theOverride.TransformToSeedType)
				throw new ArgumentException("TransformToSeedType must differ from SeedType", "theOverride");
			if (theOverride.ShouldTransform == null && theOverride.HealthThreshold <= 0)
				throw new ArgumentException("HealthThreshold must be positive unless ShouldTransform is set", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.SeedType = theOverride.SeedType;
			entry.TransformToSeedType = theOverride.TransformToSeedType;
			entry.HealthThreshold = theOverride.HealthThreshold;
			entry.ShouldTransform = theOverride.ShouldTransform;
			entry.OnTransform = theOverride.OnTransform;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				// 一个定义实例只视为一条活动注册：先移除所有仍指向该实例的旧键，
				// 避免同一对象换 Id 重新注册后留下重复项。
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("PlantTransform", "registered " + normalizedId + " (seed " + entry.SeedType + " -> " + entry.TransformToSeedType + ", trigger " + (entry.ShouldTransform != null ? "predicate" : "health <= " + entry.HealthThreshold) + ", action " + (entry.OnTransform != null ? "callback+default" : "default") + ", priority " + entry.Priority + ")");
			return theOverride;
		}

		// 重建 卡种→胜出条目 快照（Priority 降序、同优先级注册顺序降序）并更新 HasAny。仅在 sLock 内调用。
		private static void RebuildSnapshotLocked()
		{
			List<Entry> all = new List<Entry>(sById.Values);
			all.Sort(delegate(Entry a, Entry b)
			{
				int byPriority = b.Priority.CompareTo(a.Priority);
				return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
			});
			Dictionary<int, Entry> next = new Dictionary<int, Entry>();
			for (int i = 0; i < all.Count; i++)
			{
				Entry entry = all[i];
				if (!entry.Definition.IsActive) continue;
				if (!next.ContainsKey(entry.SeedType)) next[entry.SeedType] = entry;
			}
			sBySeed = next;
			sHasAny = sById.Count > 0;
		}

		private static bool TryGetEntry(int theSeedType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			Dictionary<int, Entry> snapshot = sBySeed;
			return snapshot.TryGetValue(theSeedType, out theEntry);
		}

		/// <summary>
		/// 伤害管道缝：扣血并写入 HealthAfter 后由 ModPlantDamageApi.Apply 调用。
		/// 触发条件：自定义谓词（设置时替代阈值）或实际血量在 (0, 阈值] 内。命中后先调用
		/// 自定义回调（可否决/覆盖目标/关闭状态重置，异常隔离），再执行默认动作
		/// （写 mSeedType + 按需重置 STATE_NOTREADY），返回是否发生了变身。
		/// 变身后卡种已改变，同一植物不会再次触发（天然一次性）。
		/// theHealthBefore / theLastDamage 仅供上下文快照（headless 直接调用时为 0）。
		/// </summary>
		internal static bool TryTransform(Plant thePlant, int theHealthBefore = 0, int theLastDamage = 0)
		{
			if (thePlant == null || thePlant.mDead) return false;
			if (thePlant.mPlantHealth <= 0) return false;
			Entry entry;
			if (!TryGetEntry((int)thePlant.mSeedType, out entry)) return false;
			ModPlantTransformContext ctx = null;
			if (entry.ShouldTransform != null)
			{
				ctx = BuildContext(entry, thePlant, theHealthBefore, theLastDamage);
				bool fire;
				try
				{
					using (ModContext.Activate(new ModOwner(entry.Definition.OwnerId, entry.Definition.OwnerId, null)))
						fire = entry.ShouldTransform(ctx);
				}
				catch (Exception ex) { ModDiagnostics.Log("PlantTransform.Predicate", ex.GetType().Name + ": " + ex.Message); fire = false; }
				if (!fire) return false;
			}
			else if (thePlant.mPlantHealth > entry.HealthThreshold) return false;
			if (entry.OnTransform != null)
			{
				if (ctx == null) ctx = BuildContext(entry, thePlant, theHealthBefore, theLastDamage);
				try
				{
					using (ModContext.Activate(new ModOwner(entry.Definition.OwnerId, entry.Definition.OwnerId, null)))
						entry.OnTransform(ctx);
				}
				catch (Exception ex) { ModDiagnostics.Log("PlantTransform.OnTransform", ex.GetType().Name + ": " + ex.Message); }
				if (ctx.Cancel) return false;
			}
			int target = entry.TransformToSeedType;
			if (ctx != null && ctx.TargetSeedType >= 0)
			{
				if (Plant.IsValidPlantSeedType((SeedType)ctx.TargetSeedType)) target = ctx.TargetSeedType;
				else ModDiagnostics.Log("PlantTransform.OnTransform", "ignored invalid TargetSeedType " + ctx.TargetSeedType + "; keeping rule target " + entry.TransformToSeedType);
			}
			if (!Plant.IsValidPlantSeedType((SeedType)target))
			{
				ModDiagnostics.Log("PlantTransform", "skipped invalid target seed " + target);
				return false;
			}
			int from = (int)thePlant.mSeedType;
			thePlant.mSeedType = (SeedType)target;
			PlantDefinition targetDef = Plant.GetPlantDefinition((SeedType)target);
			thePlant.mSubclass = (int)targetDef.mSubClass;
			// 目标卡种的状态机初始化：Chomper 必须处于 READY；樱桃/辣椒由 DoSpecial 倒计时驱动；
			// 其余卡种按默认重置 NOTREADY（Squash 由此进入起跳前状态）；自定义回调可关闭状态重置。
			if ((SeedType)target == SeedType.SEED_CHOMPER)
			{
				thePlant.mState = PlantState.STATE_READY;
			}
			else if (ctx == null || ctx.ResetToNotReady)
			{
				thePlant.mState = PlantState.STATE_NOTREADY;
			}
			if ((SeedType)target == SeedType.SEED_CHERRYBOMB || (SeedType)target == SeedType.SEED_JALAPENO)
			{
				thePlant.mDoSpecialCountdown = 100;
			}
			ModDiagnostics.Log("PlantTransform", "transformed seed " + from + " -> " + target + " at health " + thePlant.mPlantHealth + (ctx != null ? " (custom)" : string.Empty));
			return true;
		}

		private static ModPlantTransformContext BuildContext(Entry theEntry, Plant thePlant, int theHealthBefore, int theLastDamage)
		{
			ModPlantTransformContext ctx = new ModPlantTransformContext();
			ctx.Plant = thePlant;
			ctx.Rule = theEntry.Definition;
			ctx.Health = thePlant.mPlantHealth;
			ctx.HealthBefore = theHealthBefore;
			ctx.LastDamage = theLastDamage;
			ctx.SeedType = (int)thePlant.mSeedType;
			ctx.TargetSeedType = theEntry.TransformToSeedType;
			return ctx;
		}

		/// <summary>查询某卡种的胜出规则定义；无规则返回 null。</summary>
		public static ModPlantTransformOverride GetEffectiveOverride(int theSeedType)
		{
			Entry entry;
			if (!TryGetEntry(theSeedType, out entry)) return null;
			return entry.Definition;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPlantTransformOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModPlantTransformOverride GetOverrideCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return null;
			return entry.Definition;
		}

		private static bool TryFindById(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theId)) return false;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			lock (sLock)
			{
				return sById.TryGetValue(key, out theEntry);
			}
		}

		/// <summary>返回全部活动注册定义的副本（按卡种、Id 排序）。</summary>
		public static List<ModPlantTransformOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModPlantTransformOverride> all = new List<ModPlantTransformOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModPlantTransformOverride a, ModPlantTransformOverride b)
				{
					int bySeed = a.SeedType.CompareTo(b.SeedType);
					return bySeed != 0 ? bySeed : string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条规则（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string overrideId)
		{
			return UnregisterCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return false;
			// 只允许注销调用方自己的注册；显式传入 "其他owner:local" 不能越权删除。
			if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
			string key = entry.Definition.Id;
			lock (sLock)
			{
				// 复核键仍指向同一定义（可能已被同 Id 新注册替换）。
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("PlantTransform", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部规则（引擎热重载/卸载清理用）；返回移除条数。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("PlantTransform", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}
}

// ============================================================================
// 源文件：ModPlantInteractionApi.cs
// ============================================================================
// ============================================================================
// MOD 植物僵尸交互豁免注册表（碾压 / 投石车索敌）
// * ModGridZombieInteraction（格位物品）是"选择性启用"语义；已种植物默认参与全部原版
//   交互，故本注册表采用相反的"豁免掩码"语义：按卡种注册要忽略哪些交互。
// * 接线缝（全部 HasAny 短路，未注册时行为与原版完全等价）：
//   1. Zombie.SquishAllInSquare — 统一碾压入口（载具碾压 / 巨人砸毁 / Boss 火球行碾压），
//      按攻击类型+僵尸类型映射交互位，豁免植物被跳过（不计入 mPlantsEaten）；
//   2. Zombie.FindCatapultTarget — 投石车僵尸按列选顶部植物，豁免列不成为篮球目标。
// * 位映射（未映射组合返回 None，保持原版行为）：
//   ATTACKTYPE_DRIVE_OVER + 冰车(ZAMBONI)/雪橇(BOBSLED)/投石车(CATAPULT) → VehicleCrush；
//   ATTACKTYPE_DRIVE_OVER + Boss(BOSS) → BossFireCrush；
//   ATTACKTYPE_CHEW + 巨人(GARGANTUAR)/红眼(REDEYE_GARGANTUAR) → GargantuarSmash。
// * 按卡种注册（无需存档：热重载后由 MOD 的 OnModLoaded 重新注册）；自定义植物种子值同样支持；
//   Priority 降序、同优先级后注册胜、仅胜出条目生效（掩码不跨条目合并）。
// * 典型用途：高坚果注册 VehicleCrush | CatapultTarget → 无视冰车/雪橇碾压与投石车篮球。
// ============================================================================

namespace Lawn.Modding
{
	/// <summary>植物可豁免的僵尸交互（豁免掩码）。与 ModGridZombieInteraction（选择性启用）语义相反：这里每个位表示"该交互不作用于本植物"。</summary>
	[Flags]
	public enum ModPlantInteraction
	{
		None = 0,
		/// <summary>冰车/雪橇/投石车车辆碾压（CheckSquish → SquishAllInSquare，ATTACKTYPE_DRIVE_OVER）。</summary>
		VehicleCrush = 1,
		/// <summary>巨人/红眼砸毁（UpdateZombieGargantuar → SquishAllInSquare，ATTACKTYPE_CHEW）。</summary>
		GargantuarSmash = 2,
		/// <summary>投石车僵尸篮球索敌（FindCatapultTarget 按列选顶部植物）。</summary>
		CatapultTarget = 4,
		/// <summary>Boss 火球行碾压（SquishAllInSquare，ATTACKTYPE_DRIVE_OVER + BOSS）。</summary>
		BossFireCrush = 8
	}

	/// <summary>
	/// 一条植物交互豁免注册项。Id 注册前是本地名，Register 返回后是 owner:local。
	/// IgnoreMask 为 None 表示不豁免任何交互（也可用于显式压过更低优先级的注册）。
	/// </summary>
	public sealed class ModPlantInteractionOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标原始卡种（SeedType 枚举值，含自定义植物种子）。</summary>
		public int SeedType = -1;
		/// <summary>豁免掩码：本植物忽略哪些僵尸交互。</summary>
		public ModPlantInteraction IgnoreMask;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModPlantInteractionRegistry
	{
		private sealed class Entry
		{
			public ModPlantInteractionOverride Definition;
			public int SeedType;
			public ModPlantInteraction IgnoreMask;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		// 卡种 → 胜出条目；仅在注册变化时重建并整体替换（volatile 写），读路径无锁。
		private static volatile Dictionary<int, Entry> sBySeed = new Dictionary<int, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册豁免；原版缝（SquishAllInSquare / FindCatapultTarget）以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>
		/// 注册或覆盖一条植物交互豁免。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 本地名只能属于调用方 MOD（不能用别人的 owner 前缀）。
		/// 校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPlantInteractionOverride Register(ModPlantInteractionOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Plant interaction override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Plant interaction override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Plant interaction override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Plant interaction override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.SeedType < 0) throw new ArgumentException("SeedType cannot be negative", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.SeedType = theOverride.SeedType;
			entry.IgnoreMask = theOverride.IgnoreMask;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				// 一个定义实例只视为一条活动注册：先移除所有仍指向该实例的旧键，
				// 避免同一对象换 Id 重新注册后留下重复项。
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("PlantInteraction", "registered " + normalizedId + " (seed " + entry.SeedType + ", mask " + entry.IgnoreMask + ", priority " + entry.Priority + ")");
			return theOverride;
		}

		// 重建 卡种→胜出条目 快照（Priority 降序、同优先级注册顺序降序）并更新 HasAny。仅在 sLock 内调用。
		private static void RebuildSnapshotLocked()
		{
			List<Entry> all = new List<Entry>(sById.Values);
			all.Sort(delegate(Entry a, Entry b)
			{
				int byPriority = b.Priority.CompareTo(a.Priority);
				return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
			});
			Dictionary<int, Entry> next = new Dictionary<int, Entry>();
			for (int i = 0; i < all.Count; i++)
			{
				Entry entry = all[i];
				if (!entry.Definition.IsActive) continue;
				if (!next.ContainsKey(entry.SeedType)) next[entry.SeedType] = entry;
			}
			sBySeed = next;
			sHasAny = sById.Count > 0;
		}

		private static ModPlantInteraction ResolveIgnoreMask(int theSeedType)
		{
			if (!sHasAny) return ModPlantInteraction.None;
			Entry entry;
			Dictionary<int, Entry> snapshot = sBySeed;
			if (snapshot.TryGetValue(theSeedType, out entry) && entry != null && entry.Definition != null && entry.Definition.IsActive)
				return entry.IgnoreMask;
			return ModPlantInteraction.None;
		}

		/// <summary>查询某卡种的豁免掩码；无注册返回 false。</summary>
		public static bool TryGetIgnoreMask(int theSeedType, out ModPlantInteraction theMask)
		{
			theMask = ModPlantInteraction.None;
			if (!sHasAny) return false;
			Entry entry;
			Dictionary<int, Entry> snapshot = sBySeed;
			if (!snapshot.TryGetValue(theSeedType, out entry)) return false;
			theMask = entry.IgnoreMask;
			return true;
		}

		/// <summary>把一次碾压调用（攻击类型 + 僵尸类型）映射为交互位；未映射组合返回 None（保持原版）。</summary>
		internal static ModPlantInteraction MapCrushInteraction(Zombie theZombie, Zombie.ZombieAttackType theAttackType)
		{
			if (theZombie == null) return ModPlantInteraction.None;
			ZombieType theZombieType = theZombie.mZombieType;
			switch (theAttackType)
			{
				case Zombie.ZombieAttackType.ATTACKTYPE_DRIVE_OVER:
					if (theZombieType == ZombieType.ZOMBIE_ZAMBONI || theZombieType == ZombieType.ZOMBIE_BOBSLED || theZombieType == ZombieType.ZOMBIE_CATAPULT)
						return ModPlantInteraction.VehicleCrush;
					if (theZombieType == ZombieType.ZOMBIE_BOSS)
						return ModPlantInteraction.BossFireCrush;
					return ModPlantInteraction.None;
				case Zombie.ZombieAttackType.ATTACKTYPE_CHEW:
					if (theZombieType == ZombieType.ZOMBIE_GARGANTUAR || theZombieType == ZombieType.ZOMBIE_REDEYE_GARGANTUAR)
						return ModPlantInteraction.GargantuarSmash;
					return ModPlantInteraction.None;
			}
			return ModPlantInteraction.None;
		}

		/// <summary>缝1：植物是否豁免本次碾压（Zombie.SquishAllInSquare 调用点）。</summary>
		internal static bool IsSquashImmune(Plant thePlant, Zombie theZombie, Zombie.ZombieAttackType theAttackType)
		{
			if (thePlant == null || !sHasAny) return false;
			ModPlantInteraction bit = MapCrushInteraction(theZombie, theAttackType);
			if (bit == ModPlantInteraction.None) return false;
			return (ResolveIgnoreMask((int)thePlant.mSeedType) & bit) != 0;
		}

		/// <summary>缝2：植物是否豁免投石车索敌（Zombie.FindCatapultTarget 调用点）。</summary>
		internal static bool IsCatapultTargetImmune(Plant thePlant)
		{
			if (thePlant == null || !sHasAny) return false;
			return (ResolveIgnoreMask((int)thePlant.mSeedType) & ModPlantInteraction.CatapultTarget) != 0;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModPlantInteractionOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModPlantInteractionOverride GetOverrideCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return null;
			return entry.Definition;
		}

		private static bool TryFindById(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theId)) return false;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			lock (sLock)
			{
				return sById.TryGetValue(key, out theEntry);
			}
		}

		/// <summary>返回全部活动注册定义的副本（按卡种、Id 排序）。</summary>
		public static List<ModPlantInteractionOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModPlantInteractionOverride> all = new List<ModPlantInteractionOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModPlantInteractionOverride a, ModPlantInteractionOverride b)
				{
					int bySeed = a.SeedType.CompareTo(b.SeedType);
					return bySeed != 0 ? bySeed : string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条豁免（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string overrideId)
		{
			return UnregisterCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return false;
			// 只允许注销调用方自己的注册；显式传入 "其他owner:local" 不能越权删除。
			if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
			string key = entry.Definition.Id;
			lock (sLock)
			{
				// 复核键仍指向同一定义（可能已被同 Id 新注册替换）。
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("PlantInteraction", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部豁免（引擎热重载/卸载清理用）；返回移除条数。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("PlantInteraction", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}
}

// ============================================================================
// 源文件：ModSeedPacketStatsRegistry.cs
// ============================================================================
// ============================================================================
// MOD 卡槽数值覆盖注册表（阳光费用 / 卡牌冷却 / 开局冷却）
// * 与 ModSeedPacketStyleRegistry（卡槽背景样式）同目录同约定，共同构成卡槽通用扩展面。
// * 覆盖在原版入口生效：Plant.GetCost（阳光费用）、Plant.GetRefreshTime（使用后卡牌冷却）、
//   SeedPacket.SetPacketType 的开局冷却状态；未注册任何覆盖时热路径以单个 bool（HasAny）
//   短路，行为与原版完全等价。
// * 覆盖优先于原版全部特殊分支（含 Beghouled 调价、我是僵尸卡种、升级卡开局冷却等）。
// * Imitater 卡跟随被模仿卡种的覆盖（与原版费用/冷却解析一致）；直接注册 SEED_IMITATER
//   只在没有模仿目标时生效。
// * 同一卡种多条注册时 Priority 降序、同优先级后注册者胜出；热重载/卸载由引擎按 owner
//   调用 UnregisterByOwner 清理。
// * 冷却单位与 Plant.GetRefreshTime 返回值一致（PlantDefinition.mRefreshTime /
//   SeedPacket.mRefreshTime 的引擎内部充能计数）。原版参考值：豌豆射手/向日葵 750、
//   坚果墙/土豆雷/魅惑菇/高坚果 3000、樱桃炸弹/寒冰菇/毁灭菇/火爆辣椒 5000。
// ============================================================================

namespace Lawn.Modding
{
	/// <summary>
	/// 一条卡槽数值覆盖注册项。Id 注册前是本地名，Register 返回后是 owner:local。
	/// SunCost / CooldownRefreshTime / InitialRefreshTime 至少提供一项；为 null 的项不覆盖、保持原版。
	/// 注册后修改定义对象的字段不会改变已生效覆盖，更新请重新 Register。
	/// </summary>
	public sealed class ModSeedPacketStatsOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标原始卡种（SeedType 枚举值，含自定义植物种子）。Imitater 卡按被模仿卡种匹配本覆盖。</summary>
		public int SeedType = -1;
		/// <summary>阳光费用覆盖；null 表示不覆盖。0 是合法值（免费卡）。</summary>
		public int? SunCost;
		/// <summary>使用后卡牌冷却覆盖；null 表示不覆盖。单位与 Plant.GetRefreshTime 返回值一致。</summary>
		public int? CooldownRefreshTime;
		/// <summary>开局冷却覆盖；null 表示原版默认开局状态。0 表示开局即用（可压过升级卡等原版开局冷却规则）。单位同上。</summary>
		public int? InitialRefreshTime;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModSeedPacketStatsRegistry
	{
		private sealed class Entry
		{
			public ModSeedPacketStatsOverride Definition;
			public int SeedType;
			public int? SunCost;
			public int? CooldownRefreshTime;
			public int? InitialRefreshTime;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		// 卡种 → 胜出条目；仅在注册变化时重建并整体替换（volatile 写），读路径无锁。
		private static volatile Dictionary<int, Entry> sBySeed = new Dictionary<int, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册覆盖；原版缝（Plant.GetCost / GetRefreshTime / SeedPacket）以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>与原版一致的有效卡种解析：Imitater 且有模仿目标时按被模仿卡种，否则按原始卡种。</summary>
		internal static int ResolveEffectiveSeed(SeedType theSeedType, SeedType theImitaterType)
		{
			if (theSeedType == SeedType.SEED_IMITATER && theImitaterType != SeedType.SEED_NONE)
			{
				return (int)theImitaterType;
			}
			return (int)theSeedType;
		}

		/// <summary>
		/// 注册或覆盖一条卡槽数值。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 本地名只能属于调用方 MOD（不能用别人的 owner 前缀）。
		/// 校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModSeedPacketStatsOverride Register(ModSeedPacketStatsOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Seed packet stats override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Seed packet stats override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Seed packet stats override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Seed packet stats override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.SeedType < 0) throw new ArgumentException("SeedType cannot be negative", "theOverride");
			if (theOverride.SunCost.HasValue && theOverride.SunCost.Value < 0) throw new ArgumentException("SunCost cannot be negative", "theOverride");
			if (theOverride.CooldownRefreshTime.HasValue && theOverride.CooldownRefreshTime.Value < 0) throw new ArgumentException("CooldownRefreshTime cannot be negative", "theOverride");
			if (theOverride.InitialRefreshTime.HasValue && theOverride.InitialRefreshTime.Value < 0) throw new ArgumentException("InitialRefreshTime cannot be negative", "theOverride");
			if (!theOverride.SunCost.HasValue && !theOverride.CooldownRefreshTime.HasValue && !theOverride.InitialRefreshTime.HasValue)
				throw new ArgumentException("At least one of SunCost / CooldownRefreshTime / InitialRefreshTime must be provided", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.SeedType = theOverride.SeedType;
			entry.SunCost = theOverride.SunCost;
			entry.CooldownRefreshTime = theOverride.CooldownRefreshTime;
			entry.InitialRefreshTime = theOverride.InitialRefreshTime;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				// 一个定义实例只视为一条活动注册：先移除所有仍指向该实例的旧键，
				// 避免同一对象换 Id 重新注册后留下重复项。
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("SeedPacketStats", "registered " + normalizedId + " (seed " + entry.SeedType + ", priority " + entry.Priority + ")");
			return theOverride;
		}

		// 重建 卡种→胜出条目 快照（Priority 降序、同优先级注册顺序降序）并更新 HasAny。仅在 sLock 内调用。
		private static void RebuildSnapshotLocked()
		{
			List<Entry> all = new List<Entry>(sById.Values);
			all.Sort(delegate(Entry a, Entry b)
			{
				int byPriority = b.Priority.CompareTo(a.Priority);
				return byPriority != 0 ? byPriority : b.Order.CompareTo(a.Order);
			});
			Dictionary<int, Entry> next = new Dictionary<int, Entry>();
			for (int i = 0; i < all.Count; i++)
			{
				Entry entry = all[i];
				if (!entry.Definition.IsActive) continue;
				if (!next.ContainsKey(entry.SeedType)) next[entry.SeedType] = entry;
			}
			sBySeed = next;
			sHasAny = sById.Count > 0;
		}

		private static bool TryGetEntry(SeedType theSeedType, SeedType theImitaterType, out Entry theEntry)
		{
			theEntry = null;
			if (!sHasAny) return false;
			Dictionary<int, Entry> snapshot = sBySeed;
			return snapshot.TryGetValue(ResolveEffectiveSeed(theSeedType, theImitaterType), out theEntry);
		}

		/// <summary>查询某卡（含 Imitater 解析）的阳光费用覆盖；无覆盖返回 false。</summary>
		public static bool TryGetSunCost(SeedType theSeedType, SeedType theImitaterType, out int theCost)
		{
			theCost = 0;
			Entry entry;
			if (!TryGetEntry(theSeedType, theImitaterType, out entry)) return false;
			if (!entry.SunCost.HasValue) return false;
			theCost = entry.SunCost.Value;
			return true;
		}

		/// <summary>查询某卡（含 Imitater 解析）的使用后冷却覆盖；无覆盖返回 false。</summary>
		public static bool TryGetCooldownRefreshTime(SeedType theSeedType, SeedType theImitaterType, out int theRefreshTime)
		{
			theRefreshTime = 0;
			Entry entry;
			if (!TryGetEntry(theSeedType, theImitaterType, out entry)) return false;
			if (!entry.CooldownRefreshTime.HasValue) return false;
			theRefreshTime = entry.CooldownRefreshTime.Value;
			return true;
		}

		/// <summary>查询某卡（含 Imitater 解析）的开局冷却覆盖；无覆盖返回 false。</summary>
		public static bool TryGetInitialRefreshTime(SeedType theSeedType, SeedType theImitaterType, out int theRefreshTime)
		{
			theRefreshTime = 0;
			Entry entry;
			if (!TryGetEntry(theSeedType, theImitaterType, out entry)) return false;
			if (!entry.InitialRefreshTime.HasValue) return false;
			theRefreshTime = entry.InitialRefreshTime.Value;
			return true;
		}

		/// <summary>当前生效的阳光费用：有覆盖取覆盖值，否则取原版 Plant.GetCost。</summary>
		public static int GetEffectiveSunCost(SeedType theSeedType, SeedType theImitaterType)
		{
			int cost;
			return TryGetSunCost(theSeedType, theImitaterType, out cost) ? cost : Plant.GetCost(theSeedType, theImitaterType);
		}

		/// <summary>当前生效的使用后冷却：有覆盖取覆盖值，否则取原版 Plant.GetRefreshTime。</summary>
		public static int GetEffectiveRefreshTime(SeedType theSeedType, SeedType theImitaterType)
		{
			int refreshTime;
			return TryGetCooldownRefreshTime(theSeedType, theImitaterType, out refreshTime) ? refreshTime : Plant.GetRefreshTime(theSeedType, theImitaterType);
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModSeedPacketStatsOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModSeedPacketStatsOverride GetOverrideCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return null;
			return entry.Definition;
		}

		private static bool TryFindById(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theId)) return false;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			lock (sLock)
			{
				return sById.TryGetValue(key, out theEntry);
			}
		}

		/// <summary>所有已注册覆盖的快照。</summary>
		public static ModSeedPacketStatsOverride[] GetOverrides()
		{
			lock (sLock)
			{
				ModSeedPacketStatsOverride[] result = new ModSeedPacketStatsOverride[sById.Count];
				int i = 0;
				foreach (Entry entry in sById.Values) result[i++] = entry.Definition;
				return result;
			}
		}

		/// <summary>注销一条覆盖；本地 Id 只能注销调用方自己的。返回 false 表示 Id 不存在或不属于调用方。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string overrideId)
		{
			return UnregisterCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string theId, string theOwner)
		{
			if (string.IsNullOrEmpty(theId)) return false;
			Entry entry;
			string key;
			lock (sLock)
			{
				if (!TryFindByIdLocked(theId, theOwner, out entry)) return false;
				if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
				key = entry.Definition.Id;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("SeedPacketStats", "unregistered " + key);
			return true;
		}

		private static bool TryFindByIdLocked(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			return sById.TryGetValue(key, out theEntry);
		}

		/// <summary>清理一个 MOD 注册的所有卡槽数值覆盖（热重载/禁用）；不影响其他 MOD。返回清理数量。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (string.Equals(kv.Value.Definition.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) keys.Add(kv.Key);
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("SeedPacketStats", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}
}

// ============================================================================
// 源文件：ModSunValueRegistry.cs
// ============================================================================
// ============================================================================
// MOD 阳光数值注册表（小/中/大阳光币对应的阳光值覆盖）
// * 与 ModZombieSunDropRegistry（僵尸掉落阳光）/ ModNewspaperRageRegistry 同约定：owner 作用域、
//   owner:local Id 规范化、Priority 降序/同优先级后注册胜、按 owner 清理。按币种分桶（同一币种仅胜出条目生效）。
// * 全局机制：仅允许 COIN_SUN / COIN_SMALLSUN /
//   COIN_LARGESUN 三种阳光币种；未注册任何配置时热路径以 HasAny 短路，行为与原版完全等价（中25/小15/大50）。
// * 缝（阳光结算）：Coin.GetSunValue 与 ModNativeWorldApi.SunValue 先查本注册表（命中用覆盖值），未命中沿用原版。
//   原版掉落/生产通道（Board.AddCoin 等）不受影响，本注册表只改"一枚阳光币值多少阳光"。
// * 多 MOD 共享：各 owner 按优先级仲裁；自检应使用足够高的优先级或隔离 owner。
// ============================================================================

namespace Lawn.Modding
{
	/// <summary>
	/// 一条阳光数值覆盖配置。Id 注册前是本地名，Register 返回后是 owner:local。
	/// CoinType / Value 必填；注册后修改定义对象的字段不会改变已生效配置，更新请重新 Register。
	/// </summary>
	public sealed class ModSunValueOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>目标阳光币种（CoinType 枚举值，仅 COIN_SUN / COIN_SMALLSUN / COIN_LARGESUN）；必填。</summary>
		public int CoinType;
		/// <summary>该币种对应的阳光值（>0 整数）；必填。</summary>
		public int Value;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	public static class ModSunValueRegistry
	{
		private sealed class Entry
		{
			public ModSunValueOverride Definition;
			public int CoinType;
			public int Value;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		// 按币种分桶的胜出条目（Priority 降序、同优先级注册顺序降序）；仅在注册变化时重建（volatile 写），读路径无锁。
		private static volatile Dictionary<int, Entry> sByCoin = new Dictionary<int, Entry>();
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册配置；原版缝（Coin.GetSunValue 等）以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		private static bool IsSunCoinType(int theCoinType)
		{
			return theCoinType == (int)Lawn.CoinType.COIN_SUN
				|| theCoinType == (int)Lawn.CoinType.COIN_SMALLSUN
				|| theCoinType == (int)Lawn.CoinType.COIN_LARGESUN;
		}

		/// <summary>
		/// 注册或覆盖一条阳光数值配置。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 本地名只能属于调用方 MOD（不能用别人的 owner 前缀）。校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModSunValueOverride Register(ModSunValueOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Sun value override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Sun value override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Sun value override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Sun value override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (!IsSunCoinType(theOverride.CoinType)) throw new ArgumentException("CoinType must be COIN_SUN / COIN_SMALLSUN / COIN_LARGESUN", "theOverride");
			if (theOverride.Value <= 0) throw new ArgumentException("Value must be positive", "theOverride");
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.CoinType = theOverride.CoinType;
			entry.Value = theOverride.Value;
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				// 一个定义实例只视为一条活动注册：先移除所有仍指向该实例的旧键，
				// 避免同一对象换 Id 重新注册后留下重复项。
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("SunValue", "registered " + normalizedId + " (coin " + entry.CoinType + ", value " + entry.Value + ", priority " + entry.Priority + ")");
			return theOverride;
		}

		// 重建按币种分桶的胜出条目并更新 HasAny。仅在 sLock 内调用。
		private static void RebuildSnapshotLocked()
		{
			Dictionary<int, Entry> byCoin = new Dictionary<int, Entry>();
			foreach (Entry entry in sById.Values)
			{
				if (entry == null || !entry.Definition.IsActive) continue;
				Entry winner;
				if (!byCoin.TryGetValue(entry.CoinType, out winner)) { byCoin[entry.CoinType] = entry; continue; }
				int byPriority = entry.Priority.CompareTo(winner.Priority);
				if (byPriority > 0 || (byPriority == 0 && entry.Order > winner.Order)) byCoin[entry.CoinType] = entry;
			}
			sByCoin = byCoin;
			sHasAny = sById.Count > 0;
		}

		/// <summary>
		/// 阳光数值缝：按币种查询生效值。返回 true 表示有覆盖（theValue 为覆盖值）；
		/// 返回 false 表示该币种无覆盖（调用方沿用原版值）。theValue 在未命中时置 0。
		/// </summary>
		internal static bool TryGetSunValue(int theCoinType, out int theValue)
		{
			theValue = 0;
			if (!sHasAny) return false;
			Dictionary<int, Entry> snap = sByCoin;
			Entry winner;
			if (!snap.TryGetValue(theCoinType, out winner)) return false;
			theValue = winner.Value;
			return true;
		}

		/// <summary>查询某币种的生效配置（胜出条目）；无配置返回 null。</summary>
		public static ModSunValueOverride GetEffectiveOverride(int theCoinType)
		{
			if (!sHasAny) return null;
			Entry winner;
			if (!sByCoin.TryGetValue(theCoinType, out winner)) return null;
			return winner.Definition;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModSunValueOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModSunValueOverride GetOverrideCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return null;
			return entry.Definition;
		}

		private static bool TryFindById(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theId)) return false;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			lock (sLock)
			{
				return sById.TryGetValue(key, out theEntry);
			}
		}

		/// <summary>返回全部活动注册定义的副本（按 Id 排序）。</summary>
		public static List<ModSunValueOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModSunValueOverride> all = new List<ModSunValueOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModSunValueOverride a, ModSunValueOverride b)
				{
					return string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条配置（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string overrideId)
		{
			return UnregisterCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return false;
			// 只允许注销调用方自己的注册；显式传入 "其他owner:local" 不能越权删除。
			if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
			string key = entry.Definition.Id;
			lock (sLock)
			{
				// 复核键仍指向同一定义（可能已被同 Id 新注册替换）。
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("SunValue", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部配置（引擎热重载/卸载清理用）；返回移除条数。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("SunValue", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}
	}
}

// ============================================================================
// 源文件：ModBloverRegistry.cs
// ============================================================================
// ============================================================================
// MOD 三叶草增强注册表（迷雾时长 / 全屏伤害 / 吹帽 / 额外吹走 / 额外减速）
// * 全局单一胜出配置：不按僵尸类型分桶；多条注册时仅优先级最高（同优先级后注册）者生效；
//   未注册任何配置时热路径以 HasAny 短路。
// * 缝（三叶草使用）：Plant.DoSpecial SEED_BLOVER 分支，原版 BlowAwayFliers（气球吹走 / 迷雾 / 音效）
//   之后执行；本注册表负责迷雾时长、全屏伤害、路障帽吹落、额外吹走名单、额外减速名单。
// * 伤害走 Zombie.TakeDamage。吹走置 mBlowingAway（原版机制：每帧 +30px、x>850 时 DieWithLoot）。
//   减速走 Zombie.ApplyChill(int ticks)（原版 mChilledCounter 机制、速度 ×0.4、CanBeChilled 门控）。
// * 已知限制：蹦极僵尸移动在原版提前返回（UpdateZombiePosition/UpdateZombieBungee），减速/吹走对其无实效；
//   小鬼被巨人扔出的投掷曲线可能覆写 mPosX，吹走为尽力呈现；部分僵尸类型相位需自行限定。
// * owner 作用域、owner:local Id 规范化、Priority 降序/同优先级后注册胜、按 owner 清理。
// ============================================================================

namespace Lawn.Modding
{
	/// <summary>
	/// 一条三叶草作用规则（僵尸类型 + 可选相位/弹跳条件 + 可选联动减速）。
	/// Phases 为 null/空 = 任意相位；WhenBouncing=true 追加 IsBouncingPogo() 条件（与 Phases AND）。
	/// LinkedSlowZombieType >= 0 = 命中时联动减速该类型全部僵尸。
	/// </summary>
	public sealed class ModBloverZombieRule
	{
		/// <summary>目标僵尸类型（ZombieType 枚举值）；必填（默认 -1 会被拒绝）。</summary>
		public int ZombieType = -1;
		/// <summary>相位条件（ZombiePhase 枚举值数组）；null/空 = 任意相位。</summary>
		public int[] Phases;
		/// <summary>true = 追加要求 IsBouncingPogo()（跳跳僵尸"弹跳中"专用；与 Phases AND）。</summary>
		public bool WhenBouncing;
		/// <summary>联动减速僵尸类型（-1 = 无；>= 0 时命中此规则同时减速该类型所有僵尸）。</summary>
		public int LinkedSlowZombieType = -1;
	}

	/// <summary>
	/// 一条三叶草增强配置（全局机制，单一胜出）。Id 注册前是本地名，Register 返回后是 owner:local。
	/// 注册后修改定义对象的字段（含规则列表）不会改变已生效配置——注册时深拷贝快照，更新请重新 Register。
	/// </summary>
	public sealed class ModBloverOverride
	{
		public string OwnerId = string.Empty;
		public string Id = string.Empty;
		/// <summary>显示名（诊断/日志用）；为空时注册后取本地 Id。</summary>
		public string Name = string.Empty;
		/// <summary>全屏伤害（>=0；0 = 无伤害，默认）。示例为 50（2.5 颗豌豆）。</summary>
		public int ScreenDamage;
		/// <summary>全屏伤害的 TakeDamage 标志位（默认 0）；设置时须 &gt;= 0。</summary>
		public int? ScreenDamageFlags;
		/// <summary>迷雾吹散时长（逻辑 tick，>=0；0 = 缺省沿用原版 4000 ≈ 40s）。示例 60s ≈ 6000。</summary>
		public int FogBlownTicks;
		/// <summary>减速时长（逻辑 tick，必填 > 0）。1000 = 原版豌豆冰冻减速时长（速度 ×0.4）。</summary>
		public int SlowTicks;
		/// <summary>true = 吹掉场上所有僵尸的路障（交通锥）帽子。</summary>
		public bool RemoveConeHats;
		/// <summary>额外吹走规则列表（null/空 = 无额外吹走；气球僵尸由原版 IsFlying 覆盖，无需注册）。</summary>
		public List<ModBloverZombieRule> BlowAwayRules;
		/// <summary>额外减速规则列表（null/空 = 无额外减速）。</summary>
		public List<ModBloverZombieRule> SlowRules;
		/// <summary>优先级，数值越大越优先；同优先级后注册的胜出。默认 0。</summary>
		public int Priority;
		public bool IsActive { get; internal set; }
	}

	/// <summary>
	/// 三叶草生效配置快照（注册时从定义深拷贝；读取路径无锁）。internal 仅供缝与自检使用。
	/// </summary>
	internal sealed class ModBloverConfig
	{
		public int ScreenDamage;
		public int ScreenDamageFlags;
		public int FogBlownTicks;
		public int SlowTicks;
		public bool RemoveConeHats;
		public ModBloverZombieRule[] BlowAway;
		public ModBloverZombieRule[] Slow;
	}

	public static class ModBloverRegistry
	{
		private sealed class Entry
		{
			public ModBloverOverride Definition;
			public int ScreenDamage;
			public int ScreenDamageFlags;
			public int FogBlownTicks;
			public int SlowTicks;
			public bool RemoveConeHats;
			public ModBloverZombieRule[] BlowAway;
			public ModBloverZombieRule[] Slow;
			public int Priority;
			public long Order;
		}

		private static readonly object sLock = new object();
		private static readonly Dictionary<string, Entry> sById = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
		// 单一胜出条目（Priority 降序、同优先级注册顺序降序）；仅在注册变化时重建（volatile 写），读路径无锁。
		private static volatile Entry sWinner;
		private static volatile ModBloverConfig sWinnerConfig;
		private static volatile bool sHasAny;
		private static long sNextOrder;

		/// <summary>是否存在任何已注册配置；原版缝（Plant.DoSpecial SEED_BLOVER）以此做热路径短路。</summary>
		public static bool HasAny
		{
			get { return sHasAny; }
		}

		private static string CallerOwner(Assembly theCaller)
		{
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			string id = owner != null ? owner.Id : null;
			return string.IsNullOrEmpty(id) ? "unknown" : id;
		}

		/// <summary>
		/// 注册或覆盖一条三叶草增强配置。成功后返回同一定义，Id 已规范化为 owner:local。
		/// 本地名只能属于调用方 MOD（不能用别人的 owner 前缀）。
		/// 校验失败抛 ArgumentException / ArgumentNullException。
		/// </summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModBloverOverride Register(ModBloverOverride theOverride)
		{
			if (theOverride == null) throw new ArgumentNullException("theOverride");
			string owner = CallerOwner(Assembly.GetCallingAssembly());
			string rawId = (theOverride.Id ?? string.Empty).Trim();
			if (rawId.Length == 0) throw new ArgumentException("Blover override Id is required", "theOverride");
			int colon = rawId.IndexOf(':');
			string localId = rawId;
			if (colon == 0 || rawId[rawId.Length - 1] == ':')
				throw new ArgumentException("Blover override Id must be owner:local or a local name", "theOverride");
			if (colon > 0)
			{
				string prefix = rawId.Substring(0, colon);
				localId = rawId.Substring(colon + 1);
				if (localId.Length == 0 || localId.IndexOf(':') >= 0) throw new ArgumentException("Blover override Id is malformed", "theOverride");
				if (!string.Equals(prefix, owner, StringComparison.OrdinalIgnoreCase))
					throw new ArgumentException("Blover override Id belongs to another owner; register under your own local name", "theOverride");
			}
			if (theOverride.ScreenDamage < 0) throw new ArgumentException("ScreenDamage must be >= 0", "theOverride");
			if (theOverride.ScreenDamageFlags.HasValue && theOverride.ScreenDamageFlags.Value < 0)
				throw new ArgumentException("ScreenDamageFlags cannot be negative", "theOverride");
			if (theOverride.FogBlownTicks < 0) throw new ArgumentException("FogBlownTicks must be >= 0", "theOverride");
			if (theOverride.SlowTicks <= 0) throw new ArgumentException("SlowTicks is required and must be > 0", "theOverride");
			int zombieTypeCount = (int)ZombieType.NUM_ZOMBIE_TYPES;
			int phaseCount = Enum.GetValues(typeof(ZombiePhase)).Length;
			ValidateRules(theOverride.BlowAwayRules, "BlowAwayRules", theOverride, zombieTypeCount, phaseCount);
			ValidateRules(theOverride.SlowRules, "SlowRules", theOverride, zombieTypeCount, phaseCount);
			string normalizedId = owner + ":" + localId;
			theOverride.OwnerId = owner;
			theOverride.Id = normalizedId;
			if (string.IsNullOrEmpty(theOverride.Name)) theOverride.Name = localId;
			Entry entry = new Entry();
			entry.Definition = theOverride;
			entry.ScreenDamage = theOverride.ScreenDamage;
			entry.ScreenDamageFlags = theOverride.ScreenDamageFlags.HasValue ? theOverride.ScreenDamageFlags.Value : 0;
			entry.FogBlownTicks = theOverride.FogBlownTicks;
			entry.SlowTicks = theOverride.SlowTicks;
			entry.RemoveConeHats = theOverride.RemoveConeHats;
			entry.BlowAway = CopyRules(theOverride.BlowAwayRules);
			entry.Slow = CopyRules(theOverride.SlowRules);
			entry.Priority = theOverride.Priority;
			lock (sLock)
			{
				// 一个定义实例只视为一条活动注册：先移除所有仍指向该实例的旧键，
				// 避免同一对象换 Id 重新注册后留下重复项。
				List<string> oldKeys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
					if (ReferenceEquals(kv.Value.Definition, theOverride)) oldKeys.Add(kv.Key);
				for (int i = 0; i < oldKeys.Count; i++) sById.Remove(oldKeys[i]);
				Entry old;
				if (sById.TryGetValue(normalizedId, out old) && old != null && !ReferenceEquals(old.Definition, theOverride))
					old.Definition.IsActive = false;
				entry.Order = ++sNextOrder;
				sById[normalizedId] = entry;
				theOverride.IsActive = true;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("Blover", "registered " + normalizedId + " (dmg " + entry.ScreenDamage + ", fog " + (entry.FogBlownTicks > 0 ? entry.FogBlownTicks + "t" : "default") + ", slow " + entry.SlowTicks + "t" + (entry.RemoveConeHats ? ", cone-hats" : "") + ", blow x" + entry.BlowAway.Length + ", slowRules x" + entry.Slow.Length + ", priority " + entry.Priority + ")");
			return theOverride;
		}

		private static void ValidateRules(List<ModBloverZombieRule> theRules, string theField, ModBloverOverride theOverride, int theZombieTypeCount, int thePhaseCount)
		{
			if (theRules == null) return;
			for (int i = 0; i < theRules.Count; i++)
			{
				ModBloverZombieRule rule = theRules[i];
				if (rule == null) throw new ArgumentException("Blover override " + theField + " contains a null rule", "theOverride");
				if (rule.ZombieType < 0 || rule.ZombieType >= theZombieTypeCount)
					throw new ArgumentException("Blover override " + theField + "[" + i + "] ZombieType is out of range", "theOverride");
				if (rule.LinkedSlowZombieType != -1 && (rule.LinkedSlowZombieType < 0 || rule.LinkedSlowZombieType >= theZombieTypeCount))
					throw new ArgumentException("Blover override " + theField + "[" + i + "] LinkedSlowZombieType must be -1 or a valid ZombieType", "theOverride");
				if (rule.Phases != null)
				{
					for (int p = 0; p < rule.Phases.Length; p++)
						if (rule.Phases[p] < 0 || rule.Phases[p] >= thePhaseCount)
							throw new ArgumentException("Blover override " + theField + "[" + i + "] Phases[" + p + "] is out of range", "theOverride");
				}
			}
		}

		private static ModBloverZombieRule[] CopyRules(List<ModBloverZombieRule> theRules)
		{
			if (theRules == null || theRules.Count == 0) return new ModBloverZombieRule[0];
			ModBloverZombieRule[] copy = new ModBloverZombieRule[theRules.Count];
			for (int i = 0; i < theRules.Count; i++)
			{
				ModBloverZombieRule rule = theRules[i];
				copy[i] = new ModBloverZombieRule();
				copy[i].ZombieType = rule.ZombieType;
				copy[i].WhenBouncing = rule.WhenBouncing;
				copy[i].LinkedSlowZombieType = rule.LinkedSlowZombieType;
				copy[i].Phases = rule.Phases != null ? (int[])rule.Phases.Clone() : null;
			}
			return copy;
		}

		// 重建单一胜出条目（Priority 降序、同优先级注册顺序降序）与生效快照，并更新 HasAny。仅在 sLock 内调用。
		private static void RebuildSnapshotLocked()
		{
			Entry winner = null;
			foreach (Entry entry in sById.Values)
			{
				if (entry == null || !entry.Definition.IsActive) continue;
				if (winner == null) { winner = entry; continue; }
				int byPriority = entry.Priority.CompareTo(winner.Priority);
				if (byPriority > 0 || (byPriority == 0 && entry.Order > winner.Order)) winner = entry;
			}
			sWinner = winner;
			if (winner == null) sWinnerConfig = null;
			else
			{
				ModBloverConfig cfg = new ModBloverConfig();
				cfg.ScreenDamage = winner.ScreenDamage;
				cfg.ScreenDamageFlags = winner.ScreenDamageFlags;
				cfg.FogBlownTicks = winner.FogBlownTicks;
				cfg.SlowTicks = winner.SlowTicks;
				cfg.RemoveConeHats = winner.RemoveConeHats;
				cfg.BlowAway = winner.BlowAway;
				cfg.Slow = winner.Slow;
				sWinnerConfig = cfg;
			}
			sHasAny = sById.Count > 0;
		}

		/// <summary>三叶草缝查询端：取当前胜出配置的深拷贝快照；无配置返回 null。</summary>
		internal static ModBloverConfig TryGetBloverConfig()
		{
			if (!sHasAny) return null;
			return sWinnerConfig;
		}

		/// <summary>查询当前胜出的三叶草配置；无配置返回 null。</summary>
		public static ModBloverOverride GetEffectiveOverride()
		{
			Entry winner = sWinner;
			return winner != null ? winner.Definition : null;
		}

		/// <summary>按 Id 查询（本地 Id 用调用方 owner 补全）；不存在返回 null。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModBloverOverride GetOverride(string overrideId)
		{
			return GetOverrideCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static ModBloverOverride GetOverrideCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return null;
			return entry.Definition;
		}

		private static bool TryFindById(string theId, string theOwner, out Entry theEntry)
		{
			theEntry = null;
			if (string.IsNullOrEmpty(theId)) return false;
			string key = theId.Trim();
			if (key.Length == 0 || key[0] == ':' || key[key.Length - 1] == ':') return false;
			if (key.IndexOf(':') < 0) key = theOwner + ":" + key;
			lock (sLock)
			{
				return sById.TryGetValue(key, out theEntry);
			}
		}

		/// <summary>返回全部活动注册定义的副本（按 Id 排序）。</summary>
		public static List<ModBloverOverride> GetOverrides()
		{
			lock (sLock)
			{
				List<ModBloverOverride> all = new List<ModBloverOverride>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Value != null && kv.Value.Definition != null && kv.Value.Definition.IsActive) all.Add(kv.Value.Definition);
				}
				all.Sort(delegate(ModBloverOverride a, ModBloverOverride b)
				{
					return string.CompareOrdinal(a.Id, b.Id);
				});
				return all;
			}
		}

		/// <summary>注销一条配置（按 Id，本地 Id 用调用方 owner 补全）；返回是否移除。</summary>
		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool Unregister(string overrideId)
		{
			return UnregisterCore(overrideId, CallerOwner(Assembly.GetCallingAssembly()));
		}

		private static bool UnregisterCore(string theId, string theOwner)
		{
			Entry entry;
			if (!TryFindById(theId, theOwner, out entry)) return false;
			// 只允许注销调用方自己的注册；显式传入 "其他owner:local" 不能越权删除。
			if (!string.Equals(entry.Definition.OwnerId, theOwner, StringComparison.OrdinalIgnoreCase)) return false;
			string key = entry.Definition.Id;
			lock (sLock)
			{
				// 复核键仍指向同一定义（可能已被同 Id 新注册替换）。
				Entry current;
				if (!sById.TryGetValue(key, out current) || !ReferenceEquals(current.Definition, entry.Definition)) return false;
				sById.Remove(key);
				entry.Definition.IsActive = false;
				RebuildSnapshotLocked();
			}
			ModDiagnostics.Log("Blover", "unregistered " + key);
			return true;
		}

		/// <summary>注销某 owner 的全部配置（引擎热重载/卸载清理用）；返回移除条数。</summary>
		public static int UnregisterByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			string prefix = theOwnerId + ":";
			int count = 0;
			lock (sLock)
			{
				List<string> keys = new List<string>();
				foreach (KeyValuePair<string, Entry> kv in sById)
				{
					if (kv.Key.Length > prefix.Length && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
						keys.Add(kv.Key);
				}
				for (int i = 0; i < keys.Count; i++)
				{
					Entry entry = sById[keys[i]];
					sById.Remove(keys[i]);
					entry.Definition.IsActive = false;
					count++;
				}
				if (count > 0) RebuildSnapshotLocked();
			}
			if (count > 0) ModDiagnostics.Log("Blover", "unregistered " + count + " override(s) of owner " + theOwnerId);
			return count;
		}

		/// <summary>
		/// 三叶草使用缝（Plant.DoSpecial SEED_BLOVER 分支、原版 BlowAwayFliers 之后调用）：
		/// 迷雾时长覆盖 → 全屏伤害 → 路障帽吹落 → 额外吹走 → 额外减速（含联动减速）。
		/// 无配置 / 无棋盘时直接返回；伤害走 TakeDamage 原版管线（防具优先 / 无敌帧天然生效）。
		/// </summary>
		internal static void ApplyBloverEffects(Plant theBlover)
		{
			if (theBlover == null || !sHasAny) return;
			ModBloverConfig cfg = sWinnerConfig;
			if (cfg == null) return;
			Board board = theBlover.mBoard;
			if (board == null) return;
			if (cfg.FogBlownTicks > 0) board.mFogBlownCountDown = cfg.FogBlownTicks;
			int count = board.mZombies.Count;
			for (int i = 0; i < count; i++)
			{
				Zombie zombie = board.mZombies[i];
				if (zombie == null || zombie.mDead || zombie.IsDeadOrDying()) continue;
				if (cfg.ScreenDamage > 0)
				{
					zombie.TakeDamage(cfg.ScreenDamage, (uint)cfg.ScreenDamageFlags);
					if (zombie.mDead || zombie.IsDeadOrDying()) continue;
				}
				if (cfg.RemoveConeHats && zombie.mHelmType == HelmType.HELMTYPE_TRAFFIC_CONE)
				{
					zombie.DropHelm(0U);
				}
				if (cfg.BlowAway != null)
				{
					for (int r = 0; r < cfg.BlowAway.Length; r++)
					{
						if (RuleMatches(cfg.BlowAway[r], zombie))
						{
							zombie.mBlowingAway = true;
							break;
						}
					}
				}
				if (cfg.Slow != null)
				{
					for (int r = 0; r < cfg.Slow.Length; r++)
					{
						if (RuleMatches(cfg.Slow[r], zombie))
						{
							zombie.ApplyChill(cfg.SlowTicks);
							int linked = cfg.Slow[r].LinkedSlowZombieType;
							if (linked >= 0)
							{
								for (int j = 0; j < count; j++)
								{
									Zombie other = board.mZombies[j];
									if (other == null || other.mDead || other.IsDeadOrDying()) continue;
									if ((int)other.mZombieType == linked) other.ApplyChill(cfg.SlowTicks);
								}
							}
							break;
						}
					}
				}
			}
		}

		private static bool RuleMatches(ModBloverZombieRule theRule, Zombie theZombie)
		{
			if (theRule == null || theZombie == null) return false;
			if (theRule.ZombieType != (int)theZombie.mZombieType) return false;
			if (theRule.WhenBouncing && !theZombie.IsBouncingPogo()) return false;
			if (theRule.Phases != null && theRule.Phases.Length > 0)
			{
				bool found = false;
				for (int i = 0; i < theRule.Phases.Length; i++)
				{
					if (theRule.Phases[i] == (int)theZombie.mZombiePhase) { found = true; break; }
				}
				if (!found) return false;
			}
			return true;
		}
	}
}
