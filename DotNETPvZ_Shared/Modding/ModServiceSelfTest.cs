using System;
using System.Text;

namespace Lawn.Modding
{
	internal interface ITestModServiceContract
	{
		string Describe();
	}

	internal sealed class TestModServiceA : ITestModServiceContract
	{
		public string Describe() { return "A"; }
	}

	internal sealed class TestModServiceB : ITestModServiceContract
	{
		public string Describe() { return "B"; }
	}

	internal static class ModServiceSelfTest
	{
		internal static bool Run(StringBuilder theReport)
		{
			int passed = 0, failed = 0;
			Exception error = null;
			try
			{
				string serviceId = "selftest.service.contract";
				string opServiceId = "selftest.service.ops";
				using (ModContext.Activate(new ModOwner("svc_provider_a", "A", typeof(ModServiceSelfTest).Assembly)))
				{
					ModServiceDescriptor d = ModServiceRegistry.Register<ITestModServiceContract>(serviceId, 1, new TestModServiceA(), 1);
					if (d.OwnerId == "svc_provider_a") passed++; else failed++;
					ModServiceRegistry.RegisterOperation(opServiceId, 1, "Double", (Func<int, int>)(x => x * 2));
				}
				using (ModContext.Activate(new ModOwner("svc_provider_b", "B", typeof(ModServiceSelfTest).Assembly)))
				{
					ModServiceRegistry.Register<ITestModServiceContract>(serviceId, 2, new TestModServiceB(), 5);
				}
				ITestModServiceContract chosen;
				bool got = ModServiceRegistry.TryGetService<ITestModServiceContract>(serviceId, out chosen);
				if (got && chosen.Describe() == "B") passed++; else failed++;
				ITestModServiceContract tooHigh;
				if (!ModServiceRegistry.TryGetService<ITestModServiceContract>(serviceId, 3, out tooHigh)) passed++; else failed++;
				// 同 Owner 重新注册覆盖旧实现；同优先级时更高版本胜出
				using (ModContext.Activate(new ModOwner("svc_provider_a", "A", typeof(ModServiceSelfTest).Assembly)))
				{
					ModServiceRegistry.Register<ITestModServiceContract>(serviceId, 6, new TestModServiceA(), 5);
					ModServiceRegistry.RegisterOperation(opServiceId, 3, "Double", (Func<int, int>)(x => x * 3));
				}
				got = ModServiceRegistry.TryGetService<ITestModServiceContract>(serviceId, 5, out chosen);
				if (got && chosen.Describe() == "A") passed++; else failed++;
				Func<int, int> op;
				bool gotOp = ModServiceRegistry.TryGetOperation<Func<int, int>>(opServiceId, "double", out op);
				if (gotOp && op(7) == 21) passed++; else failed++;
				Func<int, int> wrongSig;
				if (!ModServiceRegistry.TryGetOperation<Func<int, int>>(serviceId, "Double", out wrongSig)) passed++; else failed++;
				ModServiceDescriptor[] all = ModServiceRegistry.GetServices();
				int svcCount = 0;
				foreach (ModServiceDescriptor sd in all) if (sd.ServiceId == serviceId) svcCount++;
				if (svcCount == 2) passed++; else failed++;
				bool threw = false;
				try { ModServiceRegistry.Register<ITestModServiceContract>("", 1, new TestModServiceA()); }
				catch (ArgumentException) { threw = true; }
				if (threw) passed++; else failed++;
				int removed = ModServiceRegistry.RemoveByOwner("svc_provider_a") + ModServiceRegistry.RemoveByOwner("svc_provider_b");
				if (removed == 3 && !ModServiceRegistry.TryGetService<ITestModServiceContract>(serviceId, out chosen)) passed++; else failed++;
				Func<int, int> removedOp;
				if (!ModServiceRegistry.TryGetOperation<Func<int, int>>(opServiceId, "Double", out removedOp)) passed++; else failed++;
			}
			catch (Exception ex)
			{
				error = ex; failed++;
				try
				{
					ModServiceRegistry.RemoveByOwner("svc_provider_a");
					ModServiceRegistry.RemoveByOwner("svc_provider_b");
				}
				catch { }
			}
			bool ok = failed == 0;
			theReport.AppendLine("引擎服务契约自检: " + (ok ? "通过" : "失败！") + " (" + passed + " passed, " + failed + " failed)" + (error != null ? " [" + error.Message + "]" : "（Typed接口/版本/优先级/覆盖/Owner清理/标准委托操作）"));
			return ok;
		}
	}
}
