// ============================================================================
// ModScheduler：棋盘逻辑 tick 调度公开 API。
// * 计时单位是 Board.UpdateGameObjects 的逻辑 tick，不使用真实时间。
// * 匿名任务（After/Every 传回调、不传任务 ID）：返回 int 句柄，仅本次对局有效，不跨存档。
// * 具名任务（After/Every 传 taskId + 回调）：以 owner + taskId 为稳定身份持久化；
//   读档后先以“挂起”状态恢复剩余 ticks，MOD 用相同 taskId 再次调用 After/Every
//   即可重新绑定回调并从剩余 ticks 继续（不会丢失剩余进度）。未重新绑定的任务不计时。
// * 回调异常隔离；owner 清理/热重载自动处理；所有入口不向游戏主循环抛异常。
// ============================================================================
using System;
using System.Reflection;

namespace Lawn.Modding
{
	/// <summary>
	/// 按棋盘逻辑 tick 调度回调。After = 一次性任务，Every = 周期任务；
	/// 二者都提供“匿名（不跨存档）”与“具名（可跨存档延续）”两种重载。
	/// </summary>
	public static class ModScheduler
	{
		/// <summary>
		/// 注册一次性匿名任务：<paramref name="theTicks"/> 个逻辑 tick 后触发一次（&lt;=0 按 1 处理）。
		/// 返回任务句柄（&gt;0），可用 <see cref="Cancel(object,int)"/> 取消；不随存档持久化。
		/// </summary>
		public static int After(object theBoard, int theTicks, Action theCallback)
		{
			return ModSimulationRuntime.ScheduleAfterAnonymous(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theTicks, theCallback);
		}

		/// <summary>
		/// 注册周期匿名任务：每 <paramref name="theIntervalTicks"/> 个逻辑 tick 触发一次（&lt;=0 按 1 处理），首次在 interval 个 tick 后触发。
		/// 返回任务句柄（&gt;0），可用 <see cref="Cancel(object,int)"/> 取消；不随存档持久化。
		/// </summary>
		public static int Every(object theBoard, int theIntervalTicks, Action theCallback)
		{
			return ModSimulationRuntime.ScheduleEveryAnonymous(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theIntervalTicks, theCallback);
		}

		/// <summary>
		/// 注册具名一次性任务（可跨存档延续）。<paramref name="theTaskId"/> 仅需在本 MOD 内唯一；
		/// 相同 ID 再次调用会绑定/更新回调并保留已恢复或已有的剩余 ticks（不重置进度）。
		/// 回调成功触发后任务自动移除。
		/// </summary>
		public static bool After(object theBoard, string theTaskId, int theTicks, Action theCallback)
		{
			return ModSimulationRuntime.ScheduleAfterNamed(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theTaskId, theTicks, theCallback);
		}

		/// <summary>
		/// 注册具名周期任务（可跨存档延续）。每 <paramref name="theIntervalTicks"/> 个逻辑 tick 触发一次；
		/// 相同 ID 再次调用会绑定/更新回调并保留剩余 ticks（新 interval 更小时剩余 ticks 随之收敛到新 interval）。
		/// </summary>
		public static bool Every(object theBoard, string theTaskId, int theIntervalTicks, Action theCallback)
		{
			return ModSimulationRuntime.ScheduleEveryNamed(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theTaskId, theIntervalTicks, theCallback);
		}

		/// <summary>取消自己注册的匿名任务；句柄无效或不属于自己时返回 false。</summary>
		public static bool Cancel(object theBoard, int theHandle)
		{
			return ModSimulationRuntime.CancelAnonymous(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theHandle);
		}

		/// <summary>取消自己注册的具名任务（含尚未重新绑定的挂起任务/存档快照）；不存在时返回 false。</summary>
		public static bool Cancel(object theBoard, string theTaskId)
		{
			return ModSimulationRuntime.CancelNamed(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theTaskId);
		}

		/// <summary>自己的具名任务是否存在（运行时任务或尚未重新绑定的存档快照）。</summary>
		public static bool HasTask(object theBoard, string theTaskId)
		{
			return ModSimulationRuntime.HasNamedTask(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theTaskId);
		}

		/// <summary>查询自己具名任务的剩余 ticks；不存在时返回 -1。挂起任务返回其保存的剩余 ticks。</summary>
		public static int GetRemainingTicks(object theBoard, string theTaskId)
		{
			return ModSimulationRuntime.GetRemainingTicks(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, theTaskId);
		}

		/// <summary>枚举自己当前全部具名任务 ID（含尚未重新绑定的挂起任务）。</summary>
		public static string[] GetTaskIds(object theBoard)
		{
			return ModSimulationRuntime.GetNamedTaskIds(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board);
		}

		/// <summary>移除指定 owner 在该棋盘上的全部匿名/具名任务（含任务存档快照）；返回移除的运行时任务数。</summary>
		public static int RemoveByOwner(object theBoard, string theOwnerId)
		{
			return ModSimulationRuntime.RemoveTasksByOwner(theOwnerId, theBoard as Board);
		}

		/// <summary>移除调用方 MOD 在该棋盘上的全部任务（含任务存档快照）；返回移除的运行时任务数。</summary>
		public static int RemoveByOwner(object theBoard)
		{
			return ModSimulationRuntime.RemoveTasksByOwner(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board);
		}
	}
}
