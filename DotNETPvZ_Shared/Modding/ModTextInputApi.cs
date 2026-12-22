// ============================================================================
// 通用文本输入桥接（LAWN 侧）：隔离 MonoGame.IMEHelper 程序集依赖。
// 外置 MOD（如 modMenu 的搜索框）只引用 LAWN，不直接引用 MonoGame.IMEHelper.* 类型，
// 避免 MOD 自身 ALC 未携带 IMEHelper 程序集时在 JIT 期抛 FileNotFoundException。
// ============================================================================
using System;

namespace Lawn.Modding
{
	public static class ModTextInputApi
	{
		/// <summary>
		/// 宿主 IME/软键盘提交文本入口：先送入当前获得焦点的 MOD 文本控件（旧 ModUIApi 输入框或保留式框架的可编辑控件）。
		/// 返回 true 表示已被 MOD 控件消费，宿主不得再把同一字符作为按键交给原生 KeyChar。
		/// </summary>
		public static bool HandleCommittedText(string theText)
		{
			if (string.IsNullOrEmpty(theText)) return false;
			try
			{
				if (ModUIApi.InsertInputText(theText)) return true;
				if (ModUIFramework.HandleTextInput(theText)) return true;
			}
			catch { }
			return false;
		}

		public static bool IsComposing
		{
			get
			{
				try
				{
					MonoGame.IMEHelper.IMEHandler ime = Sexy.GlobalStaticVars.gSexyAppBase != null ? Sexy.GlobalStaticVars.gSexyAppBase.mIMEHandler : null;
					return ime != null && ime.Enabled;
				}
				catch { return false; }
			}
		}

		public static void Start()
		{
			try
			{
				MonoGame.IMEHelper.IMEHandler ime = Sexy.GlobalStaticVars.gSexyAppBase != null ? Sexy.GlobalStaticVars.gSexyAppBase.mIMEHandler : null;
				if (ime != null && !ime.Enabled) ime.StartTextComposition();
			}
			catch (Exception ex) { Console.WriteLine("[mod_input] StartTextComposition 失败（已隔离）: " + ex.Message); }
		}

		public static void Stop()
		{
			try
			{
				MonoGame.IMEHelper.IMEHandler ime = Sexy.GlobalStaticVars.gSexyAppBase != null ? Sexy.GlobalStaticVars.gSexyAppBase.mIMEHandler : null;
				if (ime != null && ime.Enabled) ime.StopTextComposition();
			}
			catch (Exception ex) { Console.WriteLine("[mod_input] StopTextComposition 失败（已隔离）: " + ex.Message); }
		}
	}
}
