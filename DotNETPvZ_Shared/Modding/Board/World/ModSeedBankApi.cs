using System;
using System.Collections.Generic;
using Lawn;

namespace Lawn.Modding
{
	/// <summary>只读卡槽栏快照：槽位数量/容量、分页信息、当前选中卡与快捷查询。通过 ModSeedBankApi.GetBank 获取。</summary>
	public struct ModSeedBankInfo
	{
		internal Board mBoard;
		internal SeedBank mBank;

		public bool IsValid { get { return this.mBoard != null && this.mBank != null; } }
		/// <summary>所属棋盘对象；无卡槽栏时可能为 null。</summary>
		public object Board { get { return this.mBoard; } }
		/// <summary>底层 SeedBank（仅高级用途；跨程序集按 object 返回，普通查询请用本结构属性）。</summary>
		public object SeedBank { get { return this.mBank; } }
		public int SlotCount { get { try { return this.mBank != null ? Math.Max(0, this.mBank.mNumPackets) : 0; } catch { return 0; } } }
		/// <summary>卡槽数组容量（含当前未使用的预留空槽）；通常 >= SlotCount。</summary>
		public int Capacity
		{
			get { try { return this.mBank != null && this.mBank.mSeedPackets != null ? this.mBank.mSeedPackets.Length : 0; } catch { return 0; } }
		}
		public int PageIndex
		{
			get { try { return this.mBank != null ? Math.Max(0, this.mBank.mModPageIndex) : 0; } catch { return 0; } }
		}
		public int PageCount
		{
			get { try { return this.mBank != null ? Math.Max(1, this.mBank.mModPageCount) : 1; } catch { return 1; } }
		}
		public int PageSize
		{
			get { try { return this.mBank != null ? Math.Max(1, this.mBank.mModPageSize) : 0; } catch { return 0; } }
		}
		/// <summary>当前页第一个槽位索引（0 基，含）；无卡槽栏为 -1。</summary>
		public int PageStartIndex { get { return this.IsValid ? Math.Max(0, this.PageIndex * this.PageSize) : -1; } }
		/// <summary>当前页结束槽位索引（不含）；无卡槽栏为 -1。</summary>
		public int PageEndIndex { get { return this.IsValid ? Math.Min(this.SlotCount, this.PageStartIndex + this.PageSize) : -1; } }
		public bool HasPreviousPage { get { return this.IsValid && this.PageIndex > 0; } }
		public bool HasNextPage { get { return this.IsValid && this.PageIndex + 1 < this.PageCount; } }
		/// <summary>是否为传送带卡槽（卡片随进度追加、无需阳光/冷却）。</summary>
		public bool IsConveyorBelt
		{
			get { try { return this.mBoard != null && this.mBoard.HasConveyorBeltSeedBank(); } catch { return false; } }
		}
		/// <summary>是否为老虎机关卡卡槽。</summary>
		public bool IsSlotMachine
		{
			get { try { return this.mBoard != null && this.mBoard.mApp != null && this.mBoard.mApp.IsSlotMachineLevel(); } catch { return false; } }
		}
		/// <summary>当前鼠标持有的卡槽索引；没有持卡时返回 -1。</summary>
		public int SelectedSlotIndex { get { return this.IsValid ? ModSeedBankApi.GetSelectedSlotIndex(this.mBoard) : -1; } }
		/// <summary>全部槽位的独立快照（含空槽，索引与卡槽栏一致）。</summary>
		public ModCardSlotInfo[] Slots { get { return this.IsValid ? ModSeedBankApi.GetSlots(this.mBoard, true) : Array.Empty<ModCardSlotInfo>(); } }
		/// <summary>当前页可见的非空卡槽快照。</summary>
		public ModCardSlotInfo[] VisibleSlots { get { return this.IsValid ? ModSeedBankApi.GetVisibleSlots(this.mBoard) : Array.Empty<ModCardSlotInfo>(); } }
		public ModCardSlotInfo GetSlot(int theIndex) { return this.IsValid ? ModSeedBankApi.GetSlot(this.mBoard, theIndex) : new ModCardSlotInfo { mIndex = -1 }; }
		public ModCardSlotInfo SelectedSlot { get { return this.IsValid ? ModSeedBankApi.GetSelectedSlot(this.mBoard) : new ModCardSlotInfo { mIndex = -1 }; } }
	}

	/// <summary>
	/// 单个卡槽的只读快照。Index 为卡槽栏内稳定下标（0 基，含空槽）；IsValid 仅表示下标/容器有效，空槽请查 IsEmpty。
	/// 冷却与可用状态：IsRefreshing/RefreshCounter/RefreshTime 为原版冷却原始值；IsReady 只看卡槽自身是否可拿起；
	/// CanPickUp 还综合当前暂停/场景/阳光/种植前置条件（副作用安全，异常时返回 false）。
	/// </summary>
	public struct ModCardSlotInfo : IEquatable<ModCardSlotInfo>
	{
		internal SeedBank mBank;
		internal SeedPacket mPacket;
		internal int mIndex;

		public bool IsValid
		{
			get
			{
				try
				{
					return this.mBank != null && this.mIndex >= 0 && this.mIndex < this.mBank.mNumPackets
						&& this.mBank.mSeedPackets != null && this.mIndex < this.mBank.mSeedPackets.Length;
				}
				catch { return false; }
			}
		}
		public int Index { get { return this.IsValid ? this.mIndex : -1; } }
		/// <summary>所属棋盘（无卡槽栏时为 null）。</summary>
		public object Board { get { try { return this.mBank != null ? this.mBank.mBoard : null; } catch { return null; } } }
		/// <summary>底层 SeedPacket（仅高级用途）；空槽/无效槽可能为 null。</summary>
		public object Packet { get { return this.mPacket; } }
		public bool IsEmpty
		{
			get
			{
				try { return !this.IsValid || this.mPacket == null || this.mPacket.mPacketType == Lawn.SeedType.SEED_NONE; }
				catch { return true; }
			}
		}
		/// <summary>卡槽原始 SeedType 整数（含 SEED_IMITATER；空槽为 -1）。</summary>
		public int SeedType
		{
			get { try { return this.IsEmpty ? -1 : (int)this.mPacket.mPacketType; } catch { return -1; } }
		}
		public string SeedTypeName
		{
			get { try { return this.IsEmpty || this.mPacket == null ? null : this.mPacket.mPacketType.ToString(); } catch { return null; } }
		}
		/// <summary>模仿者的目标植物 SeedType；非模仿者或未设置时为 SEED_NONE(-1)。</summary>
		public int ImitaterType
		{
			get { try { return this.IsEmpty || this.mPacket == null ? -1 : (int)this.mPacket.mImitaterType; } catch { return -1; } }
		}
		public bool IsImitater { get { try { return !this.IsEmpty && this.mPacket.mPacketType == Lawn.SeedType.SEED_IMITATER; } catch { return false; } } }
		/// <summary>实际代表的植物：普通卡=自身 SeedType；已设置目标的模仿者=其目标 SeedType。</summary>
		public int EffectiveSeedType
		{
			get
			{
				try
				{
					if (this.IsEmpty) return -1;
					return this.mPacket.mPacketType == Lawn.SeedType.SEED_IMITATER && this.mPacket.mImitaterType != Lawn.SeedType.SEED_NONE
						? (int)this.mPacket.mImitaterType : (int)this.mPacket.mPacketType;
				}
				catch { return -1; }
			}
		}
		/// <summary>有效植物若为 MOD 自定义植物，返回其命名空间内容 Id；原版植物为 null。</summary>
		public string ContentId
		{
			get
			{
				try
				{
					int seed = this.EffectiveSeedType;
					if (seed < 0 || !ModContentRegistry.IsCustomPlant(seed)) return null;
					ModPlantDefinition def = ModContentRegistry.GetPlantDefinition(seed);
					return def != null ? def.Id : null;
				}
				catch { return null; }
			}
		}
		/// <summary>展示名：自定义植物取注册 Name，原版植物取有效 SeedType 枚举名；空槽为 null。</summary>
		public string DisplayName
		{
			get
			{
				try
				{
					int seed = this.EffectiveSeedType;
					if (seed < 0) return null;
					ModPlantDefinition def = ModContentRegistry.GetPlantDefinition(seed);
					return def != null && !string.IsNullOrEmpty(def.Name) ? def.Name : ((SeedType)seed).ToString();
				}
				catch { return null; }
			}
		}
		/// <summary>该卡槽配置的入场形态索引（长按切换后的 mModEntryFormIndex）。</summary>
		public int EntryFormIndex { get { try { return this.IsEmpty ? 0 : this.mPacket.mModEntryFormIndex; } catch { return 0; } } }
		/// <summary>按当前形态注册与 SeedBankChildren 池解析出的实际生效入场形态索引。</summary>
		public int EffectiveEntryFormIndex
		{
			get { try { return this.IsEmpty ? 0 : ModContentRegistry.GetEffectiveSeedBankEntryForm(this.EffectiveSeedType, this.mPacket.mModEntryFormIndex); } catch { return 0; } }
		}
		/// <summary>多形态卡面显示序号（1 基）；非多形态通常为 1。</summary>
		public int DisplayFormNumber
		{
			get { try { return this.IsEmpty ? 0 : ModContentRegistry.GetSeedBankDisplayNumber(this.EffectiveSeedType, this.mPacket.mModEntryFormIndex); } catch { return 0; } }
		}
		/// <summary>卡槽自身是否处于激活可拿状态（不含阳光/前置检查；被鼠标选中时会暂时为 false）。</summary>
		public bool IsActive { get { try { return !this.IsEmpty && this.mPacket.mActive; } catch { return false; } } }
		public bool IsRefreshing { get { try { return !this.IsEmpty && this.mPacket.mRefreshing; } catch { return false; } } }
		/// <summary>是否正在正常冷却（非空、未激活、未选中、非槽机滚动）。被当前鼠标持有的卡不算冷却。</summary>
		public bool IsCoolingDown
		{
			get
			{
				try
				{
					if (this.IsEmpty || this.mPacket == null) return false;
					return !this.mPacket.mActive && !this.IsSelected && this.mPacket.mSlotMachineCountDown <= 0
						&& (this.mPacket.mRefreshing || this.mPacket.mRefreshTime > 0);
				}
				catch { return false; }
			}
		}
		/// <summary>槽位自身是否已就绪（不再冷却、未在槽机滚动）；不检查当前阳光是否足够。</summary>
		public bool IsReady
		{
			get
			{
				try { return !this.IsEmpty && this.mPacket != null && this.mPacket.mActive && !this.mPacket.mRefreshing && this.mPacket.mSlotMachineCountDown <= 0; }
				catch { return false; }
			}
		}
		/// <summary>当前是否可被玩家拿起（综合暂停/场景/阳光/种植前置等原版 CanPickUp 规则；无副作用）。</summary>
		public bool CanPickUp
		{
			get { try { return !this.IsEmpty && this.mPacket != null && this.mPacket.CanPickUp(); } catch { return false; } }
		}
		/// <summary>是否正被鼠标从卡槽拿起/持有。</summary>
		public bool IsSelected
		{
			get { try { return !this.IsEmpty && ModSeedBankApi.GetSelectedSlotIndex(this.Board) == this.Index; } catch { return false; } }
		}
		public bool IsOnCurrentPage
		{
			get
			{
				try
				{
					if (!this.IsValid) return false;
					ModSeedBankInfo bank = ModSeedBankApi.GetBank(this.Board);
					return this.mIndex >= bank.PageStartIndex && this.mIndex < bank.PageEndIndex;
				}
				catch { return false; }
			}
		}
		/// <summary>当前是否在卡槽栏中可见（位于当前页且非空）。</summary>
		public bool IsVisible { get { return !this.IsEmpty && this.IsOnCurrentPage; } }
		public bool IsOnConveyorBelt { get { try { return this.IsValid && ModSeedBankApi.GetBank(this.Board).IsConveyorBelt; } catch { return false; } } }
		public int RefreshCounter { get { try { return this.IsEmpty ? 0 : this.mPacket.mRefreshCounter; } catch { return 0; } } }
		public int RefreshTime { get { try { return this.IsEmpty ? 0 : this.mPacket.mRefreshTime; } catch { return 0; } } }
		/// <summary>剩余冷却 tick；未在冷却/刷新时为 0。</summary>
		public int CooldownTicksRemaining
		{
			get
			{
				try
				{
					if (this.IsEmpty || this.mPacket == null || !this.mPacket.mRefreshing || this.mPacket.mRefreshTime <= 0) return 0;
					return Math.Max(0, this.mPacket.mRefreshTime - this.mPacket.mRefreshCounter);
				}
				catch { return 0; }
			}
		}
		public int TimesUsed { get { try { return this.IsEmpty ? 0 : this.mPacket.mTimesUsed; } catch { return 0; } } }
		public int OffsetY { get { try { return this.IsEmpty ? 0 : this.mPacket.mOffsetY; } catch { return 0; } } }
		public int SlotMachineCountDown { get { try { return this.IsEmpty ? 0 : this.mPacket.mSlotMachineCountDown; } catch { return 0; } } }
		public int X { get { try { return this.IsEmpty ? 0 : this.mPacket.mX; } catch { return 0; } } }
		public int Y { get { try { return this.IsEmpty ? 0 : this.mPacket.mY; } catch { return 0; } } }
		public int Width { get { try { return this.IsEmpty ? 0 : this.mPacket.mWidth; } catch { return 0; } } }
		public int Height { get { try { return this.IsEmpty ? 0 : this.mPacket.mHeight; } catch { return 0; } } }

		public bool Equals(ModCardSlotInfo o) { return ReferenceEquals(this.mBank, o.mBank) && ReferenceEquals(this.mPacket, o.mPacket) && this.mIndex == o.mIndex; }
		public override bool Equals(object o) { return o is ModCardSlotInfo && this.Equals((ModCardSlotInfo)o); }
		public override int GetHashCode() { unchecked { return ((this.mBank != null ? this.mBank.GetHashCode() : 0) * 397) ^ (this.mPacket != null ? this.mPacket.GetHashCode() : 0) ^ this.mIndex; } }
		public static bool operator ==(ModCardSlotInfo a, ModCardSlotInfo b) { return a.Equals(b); }
		public static bool operator !=(ModCardSlotInfo a, ModCardSlotInfo b) { return !a.Equals(b); }
	}

	/// <summary>
	/// 卡槽栏（SeedBank）只读查询 API：当前卡牌列表、空槽、冷却/刷新进度、是否可拿、鼠标持卡选中、分页与传送带/槽机模式、入场形态与自定义内容 Id。
	/// 所有方法无副作用、返回独立快照；传 null 使用当前棋盘。修改卡槽/发牌仍走既有内容、存档与布局 API。
	/// </summary>
	public static class ModSeedBankApi
	{
		private static Board Resolve(object theBoard) { return (theBoard ?? ModSceneQuery.CurrentBoard()) as Board; }

		public static ModSeedBankInfo GetBank(object theBoard = null)
		{
			Board b = Resolve(theBoard);
			ModSeedBankInfo info = new ModSeedBankInfo();
			info.mBoard = b;
			try { info.mBank = b != null ? b.mSeedBank : null; } catch { info.mBank = null; }
			return info;
		}

		public static int GetSlotCount(object theBoard = null)
		{
			try { Board b = Resolve(theBoard); return b != null && b.mSeedBank != null ? Math.Max(0, b.mSeedBank.mNumPackets) : 0; } catch { return 0; }
		}

		/// <summary>全部槽位快照；includeEmpty=true 时包含空槽并保持原始 Index，false 时仅返回非空卡槽。</summary>
		public static ModCardSlotInfo[] GetSlots(object theBoard = null, bool includeEmpty = true)
		{
			try
			{
				Board b = Resolve(theBoard); SeedBank bank = b != null ? b.mSeedBank : null;
				if (bank == null || bank.mSeedPackets == null) return Array.Empty<ModCardSlotInfo>();
				int count = Math.Min(Math.Max(0, bank.mNumPackets), bank.mSeedPackets.Length);
				List<ModCardSlotInfo> list = new List<ModCardSlotInfo>(count);
				for (int i = 0; i < count; i++)
				{
					SeedPacket packet = bank.mSeedPackets[i];
					if (!includeEmpty && (packet == null || packet.mPacketType == SeedType.SEED_NONE)) continue;
					list.Add(new ModCardSlotInfo { mBank = bank, mPacket = packet, mIndex = i });
				}
				return list.ToArray();
			}
			catch { return Array.Empty<ModCardSlotInfo>(); }
		}

		/// <summary>当前页可见的非空卡槽（按 Index 升序）。</summary>
		public static ModCardSlotInfo[] GetVisibleSlots(object theBoard = null)
		{
			try
			{
				ModSeedBankInfo info = GetBank(theBoard);
				if (!info.IsValid) return Array.Empty<ModCardSlotInfo>();
				int start = info.PageStartIndex, end = info.PageEndIndex; SeedBank bank = info.mBank;
				List<ModCardSlotInfo> list = new List<ModCardSlotInfo>(Math.Max(0, end - start));
				for (int i = Math.Max(0, start); i < end && i < bank.mSeedPackets.Length; i++)
				{
					SeedPacket packet = bank.mSeedPackets[i];
					if (packet == null || packet.mPacketType == SeedType.SEED_NONE) continue;
					list.Add(new ModCardSlotInfo { mBank = bank, mPacket = packet, mIndex = i });
				}
				return list.ToArray();
			}
			catch { return Array.Empty<ModCardSlotInfo>(); }
		}

		public static bool TryGetSlot(object theBoard, int theIndex, out ModCardSlotInfo theSlot)
		{
			theSlot = GetSlot(theBoard, theIndex);
			return theSlot.IsValid;
		}

		public static ModCardSlotInfo GetSlot(object theBoard, int theIndex)
		{
			ModCardSlotInfo slot = new ModCardSlotInfo { mIndex = -1 };
			try
			{
				Board b = Resolve(theBoard); SeedBank bank = b != null ? b.mSeedBank : null;
				if (bank == null || bank.mSeedPackets == null || theIndex < 0 || theIndex >= bank.mNumPackets || theIndex >= bank.mSeedPackets.Length) return slot;
				slot.mBank = bank; slot.mPacket = bank.mSeedPackets[theIndex]; slot.mIndex = theIndex;
				return slot;
			}
			catch { return slot; }
		}

		/// <summary>当前鼠标持有的卡槽下标；没有持卡、无效棋盘时返回 -1。</summary>
		public static int GetSelectedSlotIndex(object theBoard = null)
		{
			try
			{
				Board b = Resolve(theBoard); CursorObject cursor = b != null ? b.mCursorObject : null; SeedBank bank = b != null ? b.mSeedBank : null;
				if (cursor == null || bank == null || cursor.mCursorType != CursorType.CURSOR_TYPE_PLANT_FROM_BANK) return -1;
				int index = cursor.mSeedBankIndex;
				return index >= 0 && index < bank.mNumPackets ? index : -1;
			}
			catch { return -1; }
		}

		public static ModCardSlotInfo GetSelectedSlot(object theBoard = null)
		{
			int index = GetSelectedSlotIndex(theBoard);
			return index >= 0 ? GetSlot(theBoard, index) : new ModCardSlotInfo { mIndex = -1 };
		}

		/// <summary>按植物 SeedType 查找首个卡槽。matchImitaterTarget=true（默认）时模仿者按实际目标植物匹配；false 时只匹配卡面原始 SeedType。</summary>
		public static int FindSlotIndex(object theBoard, int theSeedType, bool matchImitaterTarget = true)
		{
			ModCardSlotInfo[] slots = GetSlots(theBoard, false);
			for (int i = 0; i < slots.Length; i++)
			{
				if ((matchImitaterTarget ? slots[i].EffectiveSeedType : slots[i].SeedType) == theSeedType) return slots[i].Index;
			}
			return -1;
		}

		public static ModCardSlotInfo[] FindSlots(object theBoard, int theSeedType, bool matchImitaterTarget = true)
		{
			ModCardSlotInfo[] slots = GetSlots(theBoard, false);
			List<ModCardSlotInfo> result = new List<ModCardSlotInfo>();
			for (int i = 0; i < slots.Length; i++)
			{
				if ((matchImitaterTarget ? slots[i].EffectiveSeedType : slots[i].SeedType) == theSeedType) result.Add(slots[i]);
			}
			return result.ToArray();
		}

		/// <summary>按命名空间内容 Id（大小写不敏感）查找卡槽；模仿者目标同样计入。未找到返回 -1。</summary>
		public static int FindSlotIndexByContentId(object theBoard, string theContentId)
		{
			if (string.IsNullOrEmpty(theContentId)) return -1;
			ModCardSlotInfo[] slots = GetSlots(theBoard, false);
			for (int i = 0; i < slots.Length; i++)
			{
				string id = slots[i].ContentId;
				if (!string.IsNullOrEmpty(id) && string.Equals(id, theContentId, StringComparison.OrdinalIgnoreCase)) return slots[i].Index;
			}
			return -1;
		}

		public static ModCardSlotInfo FindSlotByContentId(object theBoard, string theContentId)
		{
			int index = FindSlotIndexByContentId(theBoard, theContentId);
			return index >= 0 ? GetSlot(theBoard, index) : new ModCardSlotInfo { mIndex = -1 };
		}
	}
}
