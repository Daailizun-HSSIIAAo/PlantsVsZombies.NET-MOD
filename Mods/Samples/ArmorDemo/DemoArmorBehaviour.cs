// ============================================================================
// DemoArmorBehaviour：ModArmorBehaviour 子类，演示防具实例的三个生命周期回调。
//
// 引擎调用顺序（与 4 个 ModArmorEvents 事件的关系）：
//   装具：Behaviour.OnEquip(ctx)                → 事件 ArmorEquipped
//   吸收：事件 ArmorAbsorbed
//           ├─ 未破且跨过阈值：Behaviour.OnStateChange(ctx, old, new) → 事件 ArmorStateChanged
//           └─ HP 归零：       Behaviour.OnBreak(ctx, reason)        → 事件 ArmorBroken
// 回调抛出的异常会被 ModArmorApi 捕获并写入引擎日志，不会中断防具结算。
// 这里只读取 ModArmorContext 的公开字段并追加示例日志，不修改任何游戏状态。
// ============================================================================
using Lawn.Modding;

namespace ArmorDemo
{
	/// <summary>防具行为示例：OnEquip / OnStateChange / OnBreak 全部写日志（含上下文数值）。</summary>
	public sealed class DemoArmorBehaviour : ModArmorBehaviour
	{
		private readonly string mLabel;

		/// <param name="theLabel">仅用于日志区分的防具显示名。</param>
		public DemoArmorBehaviour(string theLabel)
		{
			mLabel = theLabel ?? string.Empty;
		}

		/// <summary>防具成功装到僵尸槽位后调用；ctx 为刚创建的实例快照（HP=MaxHP，档位=0）。</summary>
		public override void OnEquip(ModArmorContext theCtx)
		{
			ArmorDemoMod.WriteLog("Behaviour.OnEquip[" + mLabel + "]：" + ArmorDemoMod.DescribeContext(theCtx));
		}

		/// <summary>吸收伤害后 HP 分数跨过 States 阈值、档位变化时调用（老档位 → 新档位）。</summary>
		public override void OnStateChange(ModArmorContext theCtx, int theOldState, int theNewState)
		{
			ArmorDemoMod.WriteLog("Behaviour.OnStateChange[" + mLabel + "]：" + ArmorDemoMod.DescribeContext(theCtx) + " 档位 " + theOldState + " -> " + theNewState);
		}

		/// <summary>防具被移除时调用；Depleted=吸收至 0，Scripted=脚本卸下，Killed=僵尸死亡清理，Replaced/Stolen 同理。</summary>
		public override void OnBreak(ModArmorContext theCtx, ModArmorRemoveReason theReason)
		{
			ArmorDemoMod.WriteLog("Behaviour.OnBreak[" + mLabel + "]：" + ArmorDemoMod.DescribeContext(theCtx) + " 移除原因=" + theReason);
		}
	}
}
