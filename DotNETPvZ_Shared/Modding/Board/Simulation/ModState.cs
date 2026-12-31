// ============================================================================
// ModState：结构化棋盘状态注册/存取公开 API。
// * 注册（Register）= 全局定义 + 代码回调（create/save/restore/migrate），按 owner + key 隔离；
//   每个棋盘各自持有独立实例，不同棋盘互不影响。
// * 持久化只保存字符串（save 的返回值）与注册版本号；回调委托不序列化，热重载后重新 Register 即可。
// * 存盘时（Board.SaveToFile → WriteSection 前）自动调用 save 写出快照；
//   读档时（Board.LoadFromFile → ApplyLoaded 后、BoardLoaded 事件前）自动调用 restore；
//   版本不匹配时先调用 migrate，未提供或失败则记日志并回退到 create() 默认实例。
// * 内存中的实例按需懒创建；未注册 key 的 Get/Set 安全失败（返回 default/false 并记日志）。
// * Owner 卸载/热重载由 ModLoader.CleanupOwnerRuntime 自动清理注册表与内存槽；
//   热重载（preserveData）会先把当前状态刷新为快照，重新 Register 后自动恢复。
// ============================================================================
using System;
using System.Reflection;

namespace Lawn.Modding
{
	/// <summary>
	/// 结构化棋盘状态注册与存取。泛型类型 <typeparamref name="T"/> 即状态对象类型，必须为引用类型（class/interface/数组等）；
	/// 值类型状态请包在可变 class 中（restore 通过原地修改实例工作）。
	/// </summary>
	public static class ModState
	{
		/// <summary>
		/// 注册（或重新注册）当前 MOD 的一个棋盘状态 key。
		/// </summary>
		/// <typeparam name="T">状态对象类型（引用类型）；Get/Set 必须使用同一类型。</typeparam>
		/// <param name="key">本 MOD 内唯一的状态 key（非空、≤128 字符、不以 @ 开头）。</param>
		/// <param name="create">创建默认实例（用于首次访问、版本迁移失败/恢复失败回退、Reset）。</param>
		/// <param name="save">把实例序列化为字符串快照（返回值不能为 null；抛异常则本次保存跳过该状态并保留上次快照）。</param>
		/// <param name="restore">从字符串快照恢复实例（抛异常时回退到 create() 新建的默认实例并记日志）。</param>
		/// <param name="version">当前状态结构版本号，默认 1；随快照保存。</param>
		/// <param name="migrate">旧版本迁移回调：入参为 (快照版本, 旧快照字符串)，返回当前版本可被 restore 消费的字符串；返回 null 或抛异常视为迁移失败并回退默认实例。为 null 时版本不匹配直接回退默认实例。</param>
		/// <returns>释放返回值可注销该注册（保留已保存数据）；通常无需手动释放，卸载时由宿主自动清理。</returns>
		public static IDisposable Register<T>(string key, Func<T> create, Func<T, string> save, Action<T, string> restore, int version = 1, Func<int, string, string> migrate = null) where T : class
		{
			return ModSimulationRuntime.RegisterState<T>(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), key, create, save, restore, version, migrate);
		}

		/// <summary>当前 MOD 是否已注册该 key。</summary>
		public static bool IsRegistered(string key)
		{
			return ModSimulationRuntime.IsStateRegistered(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), key);
		}

		/// <summary>注销当前 MOD 的 key（清理注册表与全部棋盘上的内存实例；已保存的字符串快照保留，重新注册后可恢复）。</summary>
		public static bool Unregister(string key)
		{
			return ModSimulationRuntime.UnregisterState(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), key, 0);
		}

		/// <summary>
		/// 取得该棋盘上本 MOD 的状态实例（首次访问时 create，并自动应用该棋盘的存档快照）。
		/// key 未注册、类型不匹配或创建失败时记日志并返回 default(T)，不抛出。
		/// </summary>
		public static T Get<T>(object theBoard, string key)
		{
			T value;
			ModSimulationRuntime.TryGetState<T>(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, key, out value);
			return value;
		}

		/// <summary>尝试取得状态实例；未注册/未创建/类型不匹配时返回 false（value = default）。</summary>
		public static bool TryGet<T>(object theBoard, string key, out T value)
		{
			return ModSimulationRuntime.TryGetState<T>(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, key, out value);
		}

		/// <summary>替换该棋盘上此 key 的状态实例；key 未注册或类型不匹配时记日志并返回 false。</summary>
		public static bool Set<T>(object theBoard, string key, T value)
		{
			return ModSimulationRuntime.SetState<T>(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, key, value);
		}

		/// <summary>移除该棋盘上的状态实例及其存档快照；下次 Get 会重新 create 默认实例。返回是否有内容被移除。</summary>
		public static bool Remove(object theBoard, string key)
		{
			return ModSimulationRuntime.RemoveState(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, key);
		}

		/// <summary>把该棋盘上的状态重置为 create() 新建的默认实例，并移除存档快照。未注册或 create 失败返回 false。</summary>
		public static bool Reset(object theBoard, string key)
		{
			return ModSimulationRuntime.ResetState(ModSimulationRuntime.OwnerFrom(Assembly.GetCallingAssembly()), theBoard as Board, key);
		}
	}
}
