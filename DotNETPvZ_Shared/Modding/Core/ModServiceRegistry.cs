// ============================================================================
// 引擎服务契约注册表（ModServiceRegistry）。
// 提供方 MOD 注册实现；使用方只引用 LAWN 的引擎契约接口或标准委托即可可选查询、调用，
// 不需要直接引用提供方 DLL，也不需要取消 ALC 隔离或 share。注册按调用程序集 Owner 归属，
// 热重载/卸载自动移除；同一契约 id 可按 priority/version 提供多个实现并由消费者选最优。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Lawn.Modding
{
	public sealed class ModServiceDescriptor
	{
		public string ServiceId;
		public int Version;
		public int Priority;
		public string OwnerId;
		public string OwnerName;
		public string ContractTypeName;
	}

	public sealed class ModServiceOperationDescriptor
	{
		public string ServiceId;
		public string OperationName;
		public int Version;
		public int Priority;
		public string OwnerId;
		public string OwnerName;
		public string DelegateTypeName;
	}

	/// <summary>
	/// 引擎服务契约注册表：Typed 服务接口（契约类型在 LAWN/共享契约程序集）+ 标准委托操作（Func/Action 等 BCL 共享类型）。
	/// </summary>
	public static class ModServiceRegistry
	{
		private sealed class ServiceEntry
		{
			public string ServiceId, OwnerId, OwnerName, ContractTypeName;
			public int Version, Priority;
			public long Sequence;
			public object Implementation;
		}
		private sealed class OperationEntry
		{
			public string ServiceId, OperationName, OwnerId, OwnerName, DelegateTypeName;
			public int Version, Priority;
			public long Sequence;
			public Delegate Handler;
		}
		private static readonly object sLock = new object();
		private static readonly List<ServiceEntry> sServices = new List<ServiceEntry>();
		private static readonly List<OperationEntry> sOperations = new List<OperationEntry>();
		private static long sSequence;

		private static void ValidateId(string theValue, string theName)
		{
			if (string.IsNullOrEmpty(theValue)) throw new ArgumentException(theName + " 不能为空", theName);
		}

		// ================= Typed 服务接口 =================
		public static ModServiceDescriptor Register<TContract>(string theServiceId, int theVersion, TContract theImplementation, int thePriority = 0)
		{
			Assembly caller = Assembly.GetCallingAssembly();
			return RegisterCore(caller, theServiceId, theVersion, theImplementation, thePriority);
		}

		private static ModServiceDescriptor RegisterCore<TContract>(Assembly theCaller, string theServiceId, int theVersion, TContract theImplementation, int thePriority)
		{
			ValidateId(theServiceId, nameof(theServiceId));
			if (theVersion < 0) throw new ArgumentOutOfRangeException(nameof(theVersion), "服务版本不能为负");
			if (theImplementation == null) throw new ArgumentNullException(nameof(theImplementation));
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			lock (sLock)
			{
				// 同一 Owner 重复注册同一 ServiceId 覆盖旧实现（热重载/更新兼容）；不同 Owner 可并存，按 priority/version/最新注册择优。
				sServices.RemoveAll(e => string.Equals(e.ServiceId, theServiceId, StringComparison.OrdinalIgnoreCase) && string.Equals(e.OwnerId, owner.Id, StringComparison.OrdinalIgnoreCase));
				ServiceEntry entry = new ServiceEntry();
				entry.ServiceId = theServiceId; entry.Version = theVersion; entry.Priority = thePriority;
				entry.OwnerId = owner.Id; entry.OwnerName = owner.Name;
				entry.ContractTypeName = typeof(TContract).FullName;
				entry.Implementation = theImplementation;
				entry.Sequence = ++sSequence;
				sServices.Add(entry);
				return ToDescriptor(entry);
			}
		}

		public static bool TryGetService<TContract>(string theServiceId, out TContract theService)
		{
			return TryGetService<TContract>(theServiceId, 0, out theService);
		}

		public static bool TryGetService<TContract>(string theServiceId, int theMinVersion, out TContract theService)
		{
			theService = default(TContract);
			if (string.IsNullOrEmpty(theServiceId)) return false;
			ServiceEntry chosen = null;
			lock (sLock)
			{
				for (int i = 0; i < sServices.Count; i++)
				{
					ServiceEntry e = sServices[i];
					if (!string.Equals(e.ServiceId, theServiceId, StringComparison.OrdinalIgnoreCase)) continue;
					if (e.Version < theMinVersion) continue;
					if (!(e.Implementation is TContract)) continue;
					if (chosen == null || e.Priority > chosen.Priority || (e.Priority == chosen.Priority && (e.Version > chosen.Version || (e.Version == chosen.Version && e.Sequence > chosen.Sequence)))) chosen = e;
				}
			}
			if (chosen == null) return false;
			theService = (TContract)chosen.Implementation;
			return true;
		}

		public static TContract GetService<TContract>(string theServiceId, TContract theFallback = default(TContract))
		{
			TContract result;
			return TryGetService<TContract>(theServiceId, out result) ? result : theFallback;
		}

		public static bool IsServiceAvailable<TContract>(string theServiceId, int theMinVersion = 0)
		{
			TContract unused;
			return TryGetService<TContract>(theServiceId, theMinVersion, out unused);
		}

		public static ModServiceDescriptor[] GetServices()
		{
			lock (sLock) { return sServices.OrderBy(e => e.ServiceId, StringComparer.OrdinalIgnoreCase).ThenByDescending(e => e.Priority).ThenByDescending(e => e.Version).Select(ToDescriptor).ToArray(); }
		}

		private static ModServiceDescriptor ToDescriptor(ServiceEntry e)
		{
			return new ModServiceDescriptor { ServiceId = e.ServiceId, Version = e.Version, Priority = e.Priority, OwnerId = e.OwnerId, OwnerName = e.OwnerName, ContractTypeName = e.ContractTypeName };
		}

		// ================= 标准委托操作（无需共享接口，Func/Action 等 BCL 类型跨 ALC 通用） =================
		public static ModServiceOperationDescriptor RegisterOperation(string theServiceId, int theVersion, string theOperationName, Delegate theHandler, int thePriority = 0)
		{
			Assembly caller = Assembly.GetCallingAssembly();
			return RegisterOperationCore(caller, theServiceId, theVersion, theOperationName, theHandler, thePriority);
		}

		private static ModServiceOperationDescriptor RegisterOperationCore(Assembly theCaller, string theServiceId, int theVersion, string theOperationName, Delegate theHandler, int thePriority)
		{
			ValidateId(theServiceId, nameof(theServiceId));
			ValidateId(theOperationName, nameof(theOperationName));
			if (theVersion < 0) throw new ArgumentOutOfRangeException(nameof(theVersion), "服务版本不能为负");
			if (theHandler == null) throw new ArgumentNullException(nameof(theHandler));
			ModOwner owner = ModContext.ResolveOwner(theCaller);
			lock (sLock)
			{
				sOperations.RemoveAll(e => string.Equals(e.ServiceId, theServiceId, StringComparison.OrdinalIgnoreCase) && string.Equals(e.OperationName, theOperationName, StringComparison.OrdinalIgnoreCase) && string.Equals(e.OwnerId, owner.Id, StringComparison.OrdinalIgnoreCase));
				OperationEntry entry = new OperationEntry();
				entry.ServiceId = theServiceId; entry.OperationName = theOperationName; entry.Version = theVersion; entry.Priority = thePriority;
				entry.OwnerId = owner.Id; entry.OwnerName = owner.Name;
				entry.DelegateTypeName = theHandler.GetType().FullName;
				entry.Handler = theHandler;
				entry.Sequence = ++sSequence;
				sOperations.Add(entry);
				return ToOperationDescriptor(entry);
			}
		}

		public static bool TryGetOperation<TDelegate>(string theServiceId, string theOperationName, out TDelegate theHandler) where TDelegate : Delegate
		{
			return TryGetOperation<TDelegate>(theServiceId, theOperationName, 0, out theHandler);
		}

		public static bool TryGetOperation<TDelegate>(string theServiceId, string theOperationName, int theMinVersion, out TDelegate theHandler) where TDelegate : Delegate
		{
			theHandler = null;
			if (string.IsNullOrEmpty(theServiceId) || string.IsNullOrEmpty(theOperationName)) return false;
			OperationEntry chosen = null;
			lock (sLock)
			{
				for (int i = 0; i < sOperations.Count; i++)
				{
					OperationEntry e = sOperations[i];
					if (!string.Equals(e.ServiceId, theServiceId, StringComparison.OrdinalIgnoreCase)) continue;
					if (!string.Equals(e.OperationName, theOperationName, StringComparison.OrdinalIgnoreCase)) continue;
					if (e.Version < theMinVersion) continue;
					if (!(e.Handler is TDelegate)) continue;
					if (chosen == null || e.Priority > chosen.Priority || (e.Priority == chosen.Priority && (e.Version > chosen.Version || (e.Version == chosen.Version && e.Sequence > chosen.Sequence)))) chosen = e;
				}
			}
			if (chosen == null) return false;
			theHandler = (TDelegate)chosen.Handler;
			return true;
		}

		public static bool IsOperationAvailable<TDelegate>(string theServiceId, string theOperationName, int theMinVersion = 0) where TDelegate : Delegate
		{
			TDelegate unused;
			return TryGetOperation<TDelegate>(theServiceId, theOperationName, theMinVersion, out unused);
		}

		public static ModServiceOperationDescriptor[] GetOperations()
		{
			lock (sLock) { return sOperations.OrderBy(e => e.ServiceId, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.OperationName, StringComparer.OrdinalIgnoreCase).ThenByDescending(e => e.Priority).ThenByDescending(e => e.Version).Select(ToOperationDescriptor).ToArray(); }
		}

		private static ModServiceOperationDescriptor ToOperationDescriptor(OperationEntry e)
		{
			return new ModServiceOperationDescriptor { ServiceId = e.ServiceId, OperationName = e.OperationName, Version = e.Version, Priority = e.Priority, OwnerId = e.OwnerId, OwnerName = e.OwnerName, DelegateTypeName = e.DelegateTypeName };
		}

		// ================= 注销 / 清理 =================
		/// <summary>注销调用方 Owner 指定的服务接口实现（所有版本/优先级）。返回移除数量。</summary>
		public static int UnregisterService(string theServiceId)
		{
			if (string.IsNullOrEmpty(theServiceId)) return 0;
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			lock (sLock) return sServices.RemoveAll(e => string.Equals(e.ServiceId, theServiceId, StringComparison.OrdinalIgnoreCase) && string.Equals(e.OwnerId, owner, StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>注销调用方 Owner 的指定操作；theOperationName 为空时注销该 ServiceId 下调用方全部操作。</summary>
		public static int UnregisterOperation(string theServiceId, string theOperationName = null)
		{
			if (string.IsNullOrEmpty(theServiceId)) return 0;
			string owner = ModContext.ResolveOwner(Assembly.GetCallingAssembly()).Id;
			lock (sLock) return sOperations.RemoveAll(e => string.Equals(e.ServiceId, theServiceId, StringComparison.OrdinalIgnoreCase) && string.Equals(e.OwnerId, owner, StringComparison.OrdinalIgnoreCase) && (string.IsNullOrEmpty(theOperationName) || string.Equals(e.OperationName, theOperationName, StringComparison.OrdinalIgnoreCase)));
		}

		/// <summary>热重载/卸载清理：移除该 Owner 注册的全部服务实现与操作。</summary>
		public static int RemoveByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			lock (sLock)
			{
				int n = sServices.RemoveAll(e => string.Equals(e.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase));
				n += sOperations.RemoveAll(e => string.Equals(e.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase));
				return n;
			}
		}
	}
}
