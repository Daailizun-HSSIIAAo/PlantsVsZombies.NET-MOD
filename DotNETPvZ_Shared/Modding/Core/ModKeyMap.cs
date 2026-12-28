// ============================================================================
// PvZ.NET MOD 按键名映射 —— 把平台键名（MonoGame Keys.ToString()）映射为
// Sexy.KeyCode 的 int 值，供 ModEvents.KeyPressed 使用。
//
// 背景：PC 主循环轮询 Keyboard.GetState() 后以键名字符串调用 UpdateKeys；
//   本映射让 MOD 侧用统一的 KeyCode int 语义订阅按键，无需关心平台差异。
// ============================================================================
using System.Collections.Generic;

namespace Lawn.Modding
{
	/// <summary>键名 → KeyCode int 映射。</summary>
	public static class ModKeyMap
	{
		private static readonly Dictionary<string, int> sMap = new Dictionary<string, int>(System.StringComparer.Ordinal)
		{
			{ "Back", 8 },
			{ "Tab", 9 },
			{ "Return", 13 },
			{ "Escape", 27 },
			{ "Space", 32 },
			{ "End", 35 },
			{ "Home", 36 },
			{ "Left", 37 },
			{ "Up", 38 },
			{ "Right", 39 },
			{ "Down", 40 },
			{ "Delete", 46 },
			{ "PageUp", 33 },
			{ "PageDown", 34 },
		};

		/// <summary>
		/// 键名转 KeyCode int；未识别返回 -1。
		/// 支持：Back、Tab、Return、Escape、Space、End、Home、方向键、Delete、PageUp、PageDown 等具名按键，
		/// 以及 F1-F24、大写字母 A-Z（返回 ASCII 码）、数字键 D0-D9（返回对应 ASCII 码）。
		/// </summary>
		public static int FromKeyName(string theKeyName)
		{
			if (string.IsNullOrEmpty(theKeyName))
			{
				return -1;
			}
			int mapped;
			if (sMap.TryGetValue(theKeyName, out mapped))
			{
				return mapped;
			}
			if (theKeyName.Length >= 2 && theKeyName[0] == 'F')
			{
				int fnum = 0;
				bool ok = int.TryParse(theKeyName.Substring(1), out fnum);
				if (ok && fnum >= 1 && fnum <= 24)
				{
					// F1=112 起连续编号
					return 111 + fnum;
				}
			}
			if (theKeyName.Length == 1)
			{
				char c = theKeyName[0];
				if (c >= 'A' && c <= 'Z')
				{
					return c;
				}
			}
			if (theKeyName.Length == 2 && theKeyName[0] == 'D' && theKeyName[1] >= '0' && theKeyName[1] <= '9')
			{
				return 48 + (theKeyName[1] - '0');
			}
			return -1;
		}
	}
}
