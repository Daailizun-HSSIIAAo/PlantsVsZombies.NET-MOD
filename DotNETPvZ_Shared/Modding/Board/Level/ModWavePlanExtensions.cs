// ============================================================================
// 波次槽位预编排扩展 API：
// 任何“出怪编排方”（如 elite_waves 系统1）在关卡入口为某个预定出怪槽位做预算编排时，
// 可通过本 API 依次调用各 MOD 注册的规划器；规划器可申报额外消耗（从共享预算中扣除）并写入
// 本槽位的自定义附件（由宿主随棋盘存档持久化）。规划器之间、规划器与编排方之间均只依赖本契约。
// 附件在出怪时由宿主按 wave + slot 提供读取；不要求任何具体 MOD 互相引用或反射内部类型。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Lawn.Modding
{
	/// <summary>
	/// 槽位规划共享预算：调用方先预留槽位自身点数，再交给各规划器按顺序申报额外消耗。
	/// 预算只减不增，且不会超过初始可用额度。
	/// </summary>
	public sealed class ModWavePlanBudget
	{
		public int Initial { get; private set; }
		public int Remaining { get; private set; }
		public int Claimed { get; private set; }

		internal ModWavePlanBudget(int theInitial)
		{
			Initial = Math.Max(0, theInitial);
			Remaining = Initial;
			Claimed = 0;
		}

		public bool CanClaim(int thePoints)
		{
			return thePoints >= 0 && thePoints <= Remaining;
		}

		public bool TryClaim(int thePoints)
		{
			if (thePoints < 0 || thePoints > Remaining) return false;
			Remaining -= thePoints;
			Claimed += thePoints;
			return true;
		}

		internal void RestoreRemaining(int theRemaining)
		{
			Remaining = Math.Max(0, Math.Min(Initial, theRemaining));
			Claimed = Initial - Remaining;
		}
	}

	/// <summary>
	/// 单个预定槽位的规划上下文。规划器可读取槽位原型/基础类型/精英点数与当前剩余预算容量，
	/// 申报额外消耗，并写入自己 Owner 名下的附件字符串（建议 JSON；大小上限 32KB）。
	/// </summary>
	public sealed class ModWaveSlotPlanContext
	{
		public object Board { get; private set; }
		public int Wave { get; private set; }
		/// <summary>该槽位在波次出怪计划中的真实槽位索引（0 起始）。</summary>
		public int SlotIndex { get; private set; }
		public int ArchetypeId { get; private set; }
		public int BaseZombieType { get; private set; }
		/// <summary>该槽位预定精英的自身点数；0 表示普通/非精英槽位。</summary>
		public int ElitePoints { get; private set; }
		public bool IsElite { get { return ElitePoints > 0; } }
		/// <summary>槽位自身点数已预留后，可供各规划器额外申报的共享预算。</summary>
		public ModWavePlanBudget SharedBudget { get; private set; }
		/// <summary>当前该槽位允许的总点数上限（= 自身点数 + 当前剩余共享预算）；后续规划器申报越多，该值越小。</summary>
		public int CurrentPointsCapacity { get { return Math.Max(0, ElitePoints) + SharedBudget.Remaining; } }

		private string mActiveOwner;
		internal readonly Dictionary<string, string> PlannedPayloads = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		private const int MaxPayloadChars = 32768;

		/// <summary>
		/// 由出怪编排方调用：theAvailableAfterOwnCost 为预留该槽位自身 ElitePoints 后剩余的共享预算。
		/// </summary>
		public ModWaveSlotPlanContext(object theBoard, int theWave, int theSlotIndex, int theArchetypeId, int theBaseZombieType,
			int theElitePoints, int theAvailableAfterOwnCost)
		{
			Board = theBoard;
			Wave = theWave;
			SlotIndex = theSlotIndex;
			ArchetypeId = theArchetypeId;
			BaseZombieType = theBaseZombieType;
			ElitePoints = Math.Max(0, theElitePoints);
			SharedBudget = new ModWavePlanBudget(theAvailableAfterOwnCost);
		}

		/// <summary>从共享预算中申报额外消耗；返回 false 表示超额或负数，预算不变。</summary>
		public bool TryClaimBudget(int thePoints)
		{
			return SharedBudget.TryClaim(thePoints);
		}

		/// <summary>写入当前规划器 Owner 名下的槽位附件（null 表示清除该 Owner 附件）。</summary>
		public bool SetPayload(string thePayload)
		{
			if (string.IsNullOrEmpty(mActiveOwner)) return false;
			if (thePayload == null)
			{
				PlannedPayloads.Remove(mActiveOwner);
				return true;
			}
			if (thePayload.Length > MaxPayloadChars) return false;
			PlannedPayloads[mActiveOwner] = thePayload;
			return true;
		}

		internal void SetActiveOwner(string theOwnerId) { mActiveOwner = theOwnerId; }
	}

	/// <summary>
	/// 槽位预编排规划器注册表与附件存储。
	/// 规划器按 Priority 从大到小、同优先级按注册先后调用；异常互相隔离。
	/// 调用方（出怪编排方）通过 <see cref="RunSlotPlanners"/> 获得总申报额外消耗并从预算扣除；
	/// 规划器写入的附件由宿主存入棋盘 MOD 数据，读档自动恢复，出怪时通过
	/// <see cref="TryGetAttachment"/>（配合 <see cref="ModWaveApi.GetPlannedSlotIndex"/>）读取。
	/// </summary>
	public static class ModWavePlanExtensions
	{
		private const string PlanOwner = "pvz:core.mod_wave";
		private const string AttachmentKey = "slot_plan_attachments_v1";

		private sealed class PlannerEntry
		{
			public int Token;
			public string OwnerId = "unknown";
			public int Priority;
			public Action<ModWaveSlotPlanContext> Handler;
		}

		private sealed class Handle : IDisposable
		{
			private int mToken;
			public Handle(int theToken) { mToken = theToken; }
			public void Dispose()
			{
				int t = System.Threading.Interlocked.Exchange(ref mToken, 0);
				if (t != 0) RemoveByToken(t);
			}
		}

		private static readonly object sGate = new object();
		private static readonly List<PlannerEntry> sPlanners = new List<PlannerEntry>();
		private static int sNextToken;

		public static int Count { get { lock (sGate) return sPlanners.Count; } }

		private static string ResolveOwnerId()
		{
			try
			{
				ModOwner owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly());
				if (owner != null && !string.IsNullOrEmpty(owner.Id)) return owner.Id;
			}
			catch { }
			return "unknown";
		}

		/// <summary>注册一个槽位预规划器；返回句柄，Dispose 即注销。Owner 自动取调用方 MOD。</summary>
		public static IDisposable RegisterSlotPlanner(Action<ModWaveSlotPlanContext> thePlanner, int thePriority = 0)
		{
			if (thePlanner == null) throw new ArgumentNullException("thePlanner");
			string ownerId = ResolveOwnerId();
			lock (sGate)
			{
				int token = ++sNextToken;
				sPlanners.Add(new PlannerEntry { Token = token, OwnerId = ownerId, Priority = thePriority, Handler = thePlanner });
				return new Handle(token);
			}
		}

		private static void RemoveByToken(int theToken)
		{
			lock (sGate) sPlanners.RemoveAll(p => p.Token == theToken);
		}

		/// <summary>热重载/卸载清理：移除某 Owner 注册的全部槽位规划器。</summary>
		public static int RemoveByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			lock (sGate) return sPlanners.RemoveAll(p => string.Equals(p.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>
		/// 按优先级依次执行槽位规划器，持久化本槽位附件，返回本槽位申报的额外消耗总和。
		/// 调用方应在预留槽位自身点数后，把剩余共享预算传入 <see cref="ModWaveSlotPlanContext"/>。
		/// </summary>
		public static int RunSlotPlanners(ModWaveSlotPlanContext theContext)
		{
			if (theContext == null || theContext.Board == null) return 0;
			PlannerEntry[] snapshot;
			lock (sGate)
			{
				snapshot = sPlanners.OrderByDescending(p => p.Priority).ThenBy(p => p.Token).ToArray();
			}
			ClearSlotAttachmentStorage(theContext.Board, theContext.Wave, theContext.SlotIndex);
			for (int i = 0; i < snapshot.Length; i++)
			{
				PlannerEntry entry = snapshot[i];
				theContext.SetActiveOwner(entry.OwnerId);
				int savedRemaining = theContext.SharedBudget.Remaining;
				try
				{
					using (ModContext.Activate(new ModOwner(entry.OwnerId, entry.OwnerId, null)))
					{
						entry.Handler(theContext);
					}
				}
				catch (Exception ex)
				{
					// 异常规划器不得留下半申报预算或半写入附件，回滚该 Owner 本次的变更。
					theContext.SharedBudget.RestoreRemaining(savedRemaining);
					theContext.PlannedPayloads.Remove(entry.OwnerId);
					ModDiagnostics.Log("WavePlan", "slot planner exception isolated owner=" + entry.OwnerId + " wave=" + theContext.Wave
						+ " slot=" + theContext.SlotIndex + ": " + ex.GetType().Name + ": " + ex.Message);
				}
			}
			theContext.SetActiveOwner(null);
			SaveSlotAttachments(theContext);
			return theContext.SharedBudget.Claimed;
		}

		/// <summary>读取某槽位某 Owner 的预规划附件；没有返回 false。ownerId 为注册规划器时解析到的 MOD Owner Id。</summary>
		public static bool TryGetAttachment(object theBoard, int theWave, int theSlotIndex, string theOwnerId, out string thePayload)
		{
			thePayload = null;
			if (theBoard == null || theWave < 0 || theSlotIndex < 0 || string.IsNullOrEmpty(theOwnerId)) return false;
			try
			{
				JObject root = LoadAttachmentRoot(theBoard);
				JObject slots = root["slots"] as JObject;
				JObject slot = slots != null ? slots[theWave + ":" + theSlotIndex] as JObject : null;
				if (slot == null) return false;
				JObject payloads = slot["payloads"] as JObject;
				JToken payload = payloads != null ? payloads[theOwnerId] : slot[theOwnerId];
				if (payload == null || payload.Type != JTokenType.String) return false;
				thePayload = (string)payload;
				return !string.IsNullOrEmpty(thePayload);
			}
			catch { return false; }
		}

		/// <summary>读取某槽位已写入附件的 Owner 列表（调试/诊断用）。</summary>
		public static string[] GetAttachmentOwners(object theBoard, int theWave, int theSlotIndex)
		{
			if (theBoard == null || theWave < 0 || theSlotIndex < 0) return new string[0];
			try
			{
				JObject root = LoadAttachmentRoot(theBoard);
				JObject slots = root["slots"] as JObject;
				JObject slot = slots != null ? slots[theWave + ":" + theSlotIndex] as JObject : null;
				if (slot == null) return new string[0];
				JObject payloads = slot["payloads"] as JObject;
				return payloads != null ? payloads.Properties().Select(p => p.Name).ToArray() : slot.Properties().Select(p => p.Name).ToArray();
			}
			catch { return new string[0]; }
		}

		/// <summary>读取某槽位各规划器申报并从共享预算扣除的额外消耗总和（宿主持久化的规划元数据）。</summary>
		public static int GetSlotClaimedBudget(object theBoard, int theWave, int theSlotIndex)
		{
			if (theBoard == null || theWave < 0 || theSlotIndex < 0) return 0;
			try
			{
				JObject root = LoadAttachmentRoot(theBoard);
				JObject slots = root["slots"] as JObject;
				JObject slot = slots != null ? slots[theWave + ":" + theSlotIndex] as JObject : null;
				return slot != null ? Math.Max(0, (int)(slot["claimed"] ?? 0)) : 0;
			}
			catch { return 0; }
		}

		/// <summary>汇总某波所有槽位规划器申报的额外消耗（用于读档时从槽位计划与宿主附件重建预算，不依赖具体规划 MOD）。</summary>
		public static int GetWaveClaimedBudget(object theBoard, int theWave)
		{
			if (theBoard == null || theWave < 0) return 0;
			try
			{
				JObject root = LoadAttachmentRoot(theBoard);
				JObject slots = root["slots"] as JObject;
				if (slots == null) return 0;
				int total = 0;
				string prefix = theWave + ":";
				foreach (JProperty prop in slots.Properties())
				{
					if (!prop.Name.StartsWith(prefix, StringComparison.Ordinal)) continue;
					JObject slot = prop.Value as JObject;
					if (slot != null) total += Math.Max(0, (int)(slot["claimed"] ?? 0));
				}
				return total;
			}
			catch { return 0; }
		}

		/// <summary>清理整关的槽位规划附件（新关卡/重新预编排/关卡结束时调用）。</summary>
		public static void ClearSlotPlanAttachments(object theBoard)
		{
			if (theBoard == null) return;
			try
			{
				Board board = theBoard as Board;
				if (board == null || board.mModData == null) return;
				Dictionary<string, string> map;
				if (board.mModData.TryGetValue(PlanOwner, out map) && map != null) map.Remove(AttachmentKey);
			}
			catch (Exception ex)
			{
				ModDiagnostics.Log("WavePlan", "ClearSlotPlanAttachments 异常: " + ex.Message);
			}
		}

		private static JObject LoadAttachmentRoot(object theBoard)
		{
			Board board = theBoard as Board;
			if (board == null || board.mModData == null) return new JObject { ["v"] = 1, ["slots"] = new JObject() };
			Dictionary<string, string> map;
			string json;
			if (!board.mModData.TryGetValue(PlanOwner, out map) || map == null || !map.TryGetValue(AttachmentKey, out json) || string.IsNullOrEmpty(json))
				return new JObject { ["v"] = 1, ["slots"] = new JObject() };
			try
			{
				JObject root = JObject.Parse(json);
				if (root["slots"] == null || !(root["slots"] is JObject)) root["slots"] = new JObject();
				return root;
			}
			catch { return new JObject { ["v"] = 1, ["slots"] = new JObject() }; }
		}

		private static void PersistAttachmentRoot(object theBoard, JObject theRoot)
		{
			Board board = theBoard as Board;
			if (board == null) return;
			if (board.mModData == null) board.mModData = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
			JObject slots = theRoot["slots"] as JObject;
			if (slots == null || !slots.HasValues)
			{
				Dictionary<string, string> existing;
				if (board.mModData.TryGetValue(PlanOwner, out existing) && existing != null) existing.Remove(AttachmentKey);
				return;
			}
			string reason;
			if (!ModSavePersistence.TrySetValue(board.mModData, PlanOwner, AttachmentKey,
				theRoot.ToString(Formatting.None), "board", out reason))
			{
				ModDiagnostics.Log("WavePlan", "保存槽位规划附件失败 owner=" + PlanOwner + " key=" + AttachmentKey + " reason=" + (reason ?? "unknown"));
			}
		}

		private static void ClearSlotAttachmentStorage(object theBoard, int theWave, int theSlotIndex)
		{
			try
			{
				JObject root = LoadAttachmentRoot(theBoard);
				JObject slots = root["slots"] as JObject;
				if (slots == null) return;
				slots.Remove(theWave + ":" + theSlotIndex);
				PersistAttachmentRoot(theBoard, root);
			}
			catch (Exception ex) { ModDiagnostics.Log("WavePlan", "ClearSlotAttachmentStorage 异常: " + ex.Message); }
		}

		private static void SaveSlotAttachments(ModWaveSlotPlanContext theContext)
		{
			try
			{
				int claimed = theContext.SharedBudget.Claimed;
				if (claimed <= 0 && theContext.PlannedPayloads.Count == 0) return;
				JObject root = LoadAttachmentRoot(theContext.Board);
				JObject slots = root["slots"] as JObject;
				if (slots == null) { slots = new JObject(); root["slots"] = slots; }
				JObject slot = new JObject();
				slot["claimed"] = claimed;
				JObject payloads = new JObject();
				foreach (KeyValuePair<string, string> kv in theContext.PlannedPayloads) payloads[kv.Key] = kv.Value;
				slot["payloads"] = payloads;
				slots[theContext.Wave + ":" + theContext.SlotIndex] = slot;
				PersistAttachmentRoot(theContext.Board, root);
			}
			catch (Exception ex) { ModDiagnostics.Log("WavePlan", "SaveSlotAttachments 异常: " + ex.Message); }
		}
	}
}
