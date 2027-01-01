using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Sexy
{
	/// <summary>缩放策略：统一将固定 800x480 逻辑画布映射到实际后缓冲尺寸。</summary>
	public enum DisplayScaleMode
	{
		/// <summary>保持逻辑画布比例并居中，多余区域留黑边（可选）。</summary>
		Fit = 0,
		/// <summary>X/Y 分别缩放填满整个窗口，不保留黑边；窗口比例不同时画面会轻微拉伸（默认）。</summary>
		Stretch = 1,
		/// <summary>保持比例放大到铺满窗口，超出屏幕的部分裁掉并居中。</summary>
		Crop = 2,
		/// <summary>取不小于 1 的最大整数倍整数缩放并居中；不足 1 倍时回退 Fit。</summary>
		Integer = 3
	}

	/// <summary>可持久化的显示设置。所有字段在加载时都会容错并归一化。</summary>
	public sealed class DisplaySettings
	{
		public const DisplayScaleMode DefaultScaleMode = DisplayScaleMode.Stretch;

		public int Width = 1600;
		public int Height = 960;
		public bool FullScreen = false;
		public bool Borderless = false;
		public DisplayScaleMode ScaleMode = DefaultScaleMode;
		/// <summary>宽屏适配开关（默认关闭）：开启后虚拟画布宽度随窗口宽高比扩展（5:3..21:9），窄于 5:3 保持黑边。</summary>
		public bool WideScreen = false;

		public const int MinWidth = 320;
		public const int MaxWidth = 7680;
		public const int MinHeight = 240;
		public const int MaxHeight = 4320;

		public DisplaySettings Clone()
		{
			return new DisplaySettings
			{
				Width = this.Width,
				Height = this.Height,
				FullScreen = this.FullScreen,
				Borderless = this.Borderless,
				ScaleMode = this.ScaleMode,
				WideScreen = this.WideScreen
			};
		}

		public bool SameValues(DisplaySettings theOther)
		{
			if (theOther == null) return false;
			return this.Width == theOther.Width
				&& this.Height == theOther.Height
				&& this.FullScreen == theOther.FullScreen
				&& this.Borderless == theOther.Borderless
				&& this.ScaleMode == theOther.ScaleMode
				&& this.WideScreen == theOther.WideScreen;
		}

		/// <summary>钳制非法数值，未知缩放策略回退 Fit。</summary>
		public void Normalize()
		{
			if (!Enum.IsDefined(typeof(DisplayScaleMode), this.ScaleMode))
			{
				this.ScaleMode = DefaultScaleMode;
			}
			if (this.Width <= 0) this.Width = 800;
			if (this.Height <= 0) this.Height = 480;
			if (this.Width < MinWidth) this.Width = MinWidth;
			if (this.Width > MaxWidth) this.Width = MaxWidth;
			if (this.Height < MinHeight) this.Height = MinHeight;
			if (this.Height > MaxHeight) this.Height = MaxHeight;
		}

		public string ToJson()
		{
			JObject obj = new JObject();
			obj["width"] = this.Width;
			obj["height"] = this.Height;
			obj["fullScreen"] = this.FullScreen;
			obj["borderless"] = this.Borderless;
			obj["scaleMode"] = this.ScaleMode.ToString();
			obj["wideScreen"] = this.WideScreen;
			return obj.ToString(Formatting.Indented);
		}

		/// <summary>解析 JSON；无法解析时返回 null 并输出错误。字段级非法值会被归一化。</summary>
		public static DisplaySettings ParseJson(string theJson, out string theError)
		{
			theError = null;
			if (string.IsNullOrWhiteSpace(theJson))
			{
				theError = "empty display settings";
				return null;
			}
			try
			{
				JObject obj = JObject.Parse(theJson);
				DisplaySettings settings = new DisplaySettings();
				settings.Width = ReadInt(obj, "width", settings.Width);
				settings.Height = ReadInt(obj, "height", settings.Height);
				settings.FullScreen = ReadBool(obj, "fullScreen", settings.FullScreen);
				settings.Borderless = ReadBool(obj, "borderless", settings.Borderless);
				settings.WideScreen = ReadBool(obj, "wideScreen", settings.WideScreen);
				string modeText = ReadString(obj, "scaleMode", settings.ScaleMode.ToString());
				DisplayScaleMode mode;
				if (TryParseScaleMode(modeText, out mode))
				{
					settings.ScaleMode = mode;
				}
				else
				{
					settings.ScaleMode = DefaultScaleMode;
				}
				settings.Normalize();
				return settings;
			}
			catch (Exception ex)
			{
				theError = ex.Message;
				return null;
			}
		}

		public static bool TryParseScaleMode(string theText, out DisplayScaleMode theMode)
		{
			theMode = DefaultScaleMode;
			if (string.IsNullOrWhiteSpace(theText)) return false;
			string text = theText.Trim();
			if (string.Equals(text, "Fit", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(text, "Letterbox", StringComparison.OrdinalIgnoreCase))
			{
				theMode = DisplayScaleMode.Fit;
				return true;
			}
			if (string.Equals(text, "Stretch", StringComparison.OrdinalIgnoreCase))
			{
				theMode = DisplayScaleMode.Stretch;
				return true;
			}
			if (string.Equals(text, "Crop", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(text, "Fill", StringComparison.OrdinalIgnoreCase))
			{
				theMode = DisplayScaleMode.Crop;
				return true;
			}
			if (string.Equals(text, "Integer", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(text, "Int", StringComparison.OrdinalIgnoreCase))
			{
				theMode = DisplayScaleMode.Integer;
				return true;
			}
			int numeric;
			if (int.TryParse(text, out numeric) && Enum.IsDefined(typeof(DisplayScaleMode), numeric))
			{
				theMode = (DisplayScaleMode)numeric;
				return true;
			}
			return false;
		}

		public static string GetScaleModeDisplayName(DisplayScaleMode theMode)
		{
			switch (theMode)
			{
				case DisplayScaleMode.Fit: return "适应屏幕 (保持比例/黑边)";
				case DisplayScaleMode.Stretch: return "拉伸填满 (可能变形)";
				case DisplayScaleMode.Crop: return "裁剪填满 (保持比例)";
				case DisplayScaleMode.Integer: return "整数倍缩放 (像素清晰)";
				default: return theMode.ToString();
			}
		}

		private static JToken Find(JObject theObj, string theName)
		{
			foreach (JProperty prop in theObj.Properties())
			{
				if (string.Equals(prop.Name, theName, StringComparison.OrdinalIgnoreCase))
				{
					return prop.Value;
				}
			}
			return null;
		}

		private static int ReadInt(JObject theObj, string theName, int theDefault)
		{
			JToken token = Find(theObj, theName);
			if (token == null || token.Type == JTokenType.Null) return theDefault;
			if (token.Type == JTokenType.Integer)
			{
				try
				{
					return token.Value<int>();
				}
				catch
				{
					return theDefault;
				}
			}
			if (token.Type == JTokenType.String)
			{
				int value;
				if (int.TryParse(token.Value<string>(), out value)) return value;
			}
			return theDefault;
		}

		private static bool ReadBool(JObject theObj, string theName, bool theDefault)
		{
			JToken token = Find(theObj, theName);
			if (token == null || token.Type == JTokenType.Null) return theDefault;
			if (token.Type == JTokenType.Boolean)
			{
				try
				{
					return token.Value<bool>();
				}
				catch
				{
					return theDefault;
				}
			}
			if (token.Type == JTokenType.String)
			{
				bool value;
				if (bool.TryParse(token.Value<string>(), out value)) return value;
			}
			return theDefault;
		}

		private static string ReadString(JObject theObj, string theName, string theDefault)
		{
			JToken token = Find(theObj, theName);
			if (token == null || token.Type == JTokenType.Null) return theDefault;
			return token.ToString();
		}
	}

	public struct DisplayResolution : IEquatable<DisplayResolution>
	{
		public int Width;
		public int Height;

		public DisplayResolution(int theWidth, int theHeight)
		{
			this.Width = theWidth;
			this.Height = theHeight;
		}

		public bool Equals(DisplayResolution theOther)
		{
			return this.Width == theOther.Width && this.Height == theOther.Height;
		}

		public override bool Equals(object theOther)
		{
			return theOther is DisplayResolution && this.Equals((DisplayResolution)theOther);
		}

		public override int GetHashCode()
		{
			return (this.Width * 397) ^ this.Height;
		}

		public override string ToString()
		{
			return this.Width + "x" + this.Height;
		}
	}
}
