using System;

namespace Lawn.Modding
{
	/// <summary>形态切换请求结果（统一语言：官方手势与第三方触发器复用）。</summary>
	public enum ModPlantFormSwitchOutcome
	{
		Success = 0,
		InvalidCarrier = 1,
		FormsDisabled = 2,
		InvalidTargetIndex = 3,
		SameForm = 4,
		Cooldown = 5,
		InsufficientSun = 6,
		Rejected = 7,
		/// <summary>目标形态尚未解锁（由 ModAwardUnlockApi 绑定形态解锁规则）。</summary>
		Locked = 8
	}

	/// <summary>
	/// 多形态切换的统一公开扩展入口。
	/// 官方仅内置三种切换方式：ModPlantFormSwitch.TriggerPlantLongPress（长按已种下的植物切换）、
	/// TriggerLoadoutLongPress（关卡外选卡界面的卡牌长按选择带入形态）、
	/// TriggerSeedBankLongPress（关卡内长按卡槽选择该卡槽下一次种下的形态）。
	/// 其他切换路径（生命阈值、攻击计数、阳光、波次、环境、相邻植物等）由第三方 MOD 通过
	/// OnTick / ModEvents / 自己的手势 Hook 调用 RequestSwitch / TrySwitchToNext 实现，引擎不内置这些触发器。
	/// </summary>
	public static class ModPlantFormSwitch
	{
		/// <summary>官方长按已种下植物切换。</summary>
		public const string TriggerPlantLongPress = "official.plant.long_press";
		/// <summary>旧名称兼容别名：现在实际对应长按植物切换，不再是点击切换。</summary>
		public const string TriggerClick = TriggerPlantLongPress;
		/// <summary>官方选卡界面卡牌长按选择带入形态（Loadout 作用域；进入关卡前配置）。</summary>
		public const string TriggerLoadoutLongPress = "official.loadout.long_press";
		/// <summary>官方关卡内长按卡槽选择即将种下的形态（Runtime 卡槽作用域；植物放下后不可再通过长按切换）。</summary>
		public const string TriggerSeedBankLongPress = "official.seed_bank.long_press";
		/// <summary>长按判定阈值（逻辑 tick，100Hz 约 0.3 秒）；选卡与关卡内卡槽共用同一手势阈值。</summary>
		public const int LongPressTicks = 30;

		public static readonly string[] OfficialTriggers = new string[] { TriggerPlantLongPress, TriggerLoadoutLongPress, TriggerSeedBankLongPress };

		public static bool IsOfficialTrigger(string theTriggerId)
		{
			if (string.IsNullOrEmpty(theTriggerId)) return false;
			for (int i = 0; i < OfficialTriggers.Length; i++)
			{
				if (string.Equals(OfficialTriggers[i], theTriggerId, StringComparison.OrdinalIgnoreCase)) return true;
			}
			return false;
		}

		/// <summary>请求把植物切换到指定形态。默认遵守目标形态冷却与阳光消耗，不触发 OnClick。third-party triggerId 自由命名。</summary>
		public static ModPlantFormSwitchOutcome RequestSwitch(object thePlant, int theTargetFormIndex, string theTriggerId)
		{
			return RequestSwitch(thePlant, theTargetFormIndex, theTriggerId, false, true, true, false);
		}

		/// <summary>完整参数：可指定是否绕过冷却、是否支付阳光、是否播放提示音、是否调用旧式 OnClick 回调。</summary>
		public static ModPlantFormSwitchOutcome RequestSwitch(object thePlant, int theTargetFormIndex, string theTriggerId, bool theBypassCooldown, bool thePaySun, bool thePlaySound, bool theInvokeOnClick = false)
		{
			return ModContentRegistry.SwitchFormCore(thePlant as Plant, theTargetFormIndex, theTriggerId, theBypassCooldown, thePaySun, thePlaySound, theInvokeOnClick);
		}

		/// <summary>按注册顺序循环到下一形态；遵守冷却/阳光。第三方可自行加前置条件（生命、波次、计时器等）。</summary>
		public static ModPlantFormSwitchOutcome TrySwitchToNext(object thePlant, string theTriggerId, bool theBypassCooldown = false, bool thePaySun = true)
		{
			Plant p = thePlant as Plant;
			ModPlantFormDefinition[] forms = p != null ? ModContentRegistry.GetForms((int)p.mSeedType) : null;
			if (p == null || forms == null || forms.Length == 0) return ModPlantFormSwitchOutcome.InvalidCarrier;
			int oldIndex = p.mModFormIndex;
			if (oldIndex < 0 || oldIndex >= forms.Length) oldIndex = 0;
			int next = ModContentRegistry.GetNextAvailableFormIndex((int)p.mSeedType, oldIndex);
			if (next == oldIndex && forms.Length > 1) return ModPlantFormSwitchOutcome.Locked;
			return RequestSwitch(p, next, theTriggerId, theBypassCooldown, thePaySun, true, false);
		}

		public static int GetCurrentFormIndex(object thePlant)
		{
			return ModContentRegistry.GetForm(thePlant);
		}
	}
}
