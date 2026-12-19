using System;

namespace Lawn.Modding
{
	/// <summary>状态变化通用事件（僵尸与植物同时受益）。实体参数为 Zombie/Plant 实例（object 暴露）；逐订阅者异常隔离。</summary>
	public static class ModStatusEvents
	{
		/// <summary>状态成功施加（层数结算后）：实体、状态 Id、最终层数、ApplyStatus 的 theSource 原样。</summary>
		public static event Action<object, string, int, object> StatusApplied;

		/// <summary>状态自然到期：实体、状态 Id。</summary>
		public static event Action<object, string> StatusExpired;

		/// <summary>状态被主动移除/清空/所属定义失活清理：实体、状态 Id。</summary>
		public static event Action<object, string> StatusRemoved;

		internal static void RaiseApplied(object theEntity, string theStatusId, int theStacks, object theSource)
		{
			Console.WriteLine("[mod_status] 施加 " + theStatusId + " -> " + EntityName(theEntity) + " 层=" + theStacks + " 来源=" + (theSource != null ? theSource.GetType().Name : "null"));
			Action<object, string, int, object> handler = StatusApplied;
			if (handler == null) return;
			Delegate[] list = handler.GetInvocationList();
			for (int i = 0; i < list.Length; i++)
			{
				try { ((Action<object, string, int, object>)list[i])(theEntity, theStatusId, theStacks, theSource); }
				catch (Exception ex) { Console.WriteLine("[mod_status] StatusApplied 订阅者异常（已隔离）: " + ex.Message); }
			}
		}

		internal static void RaiseExpired(object theEntity, string theStatusId)
		{
			Console.WriteLine("[mod_status] 到期 " + theStatusId + " <- " + EntityName(theEntity));
			Action<object, string> handler = StatusExpired;
			if (handler == null) return;
			Delegate[] list = handler.GetInvocationList();
			for (int i = 0; i < list.Length; i++)
			{
				try { ((Action<object, string>)list[i])(theEntity, theStatusId); }
				catch (Exception ex) { Console.WriteLine("[mod_status] StatusExpired 订阅者异常（已隔离）: " + ex.Message); }
			}
		}

		internal static void RaiseRemoved(object theEntity, string theStatusId)
		{
			Console.WriteLine("[mod_status] 移除 " + theStatusId + " <- " + EntityName(theEntity));
			Action<object, string> handler = StatusRemoved;
			if (handler == null) return;
			Delegate[] list = handler.GetInvocationList();
			for (int i = 0; i < list.Length; i++)
			{
				try { ((Action<object, string>)list[i])(theEntity, theStatusId); }
				catch (Exception ex) { Console.WriteLine("[mod_status] StatusRemoved 订阅者异常（已隔离）: " + ex.Message); }
			}
		}

		private static string EntityName(object e)
		{
			if (e is Plant) return "Plant";
			if (e is Zombie) return "Zombie";
			return e != null ? e.GetType().Name : "null";
		}
	}
}
