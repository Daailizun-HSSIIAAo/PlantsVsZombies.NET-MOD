// ============================================================================
// 联机框架：内容握手指纹。
// 握手比较：协议版本 + 游戏版本 + 已加载 MOD 集合（加载顺序/Id/版本/内容摘要）+ 模式 Id/版本。
// 与存档指纹（只统计玩法 MOD）不同：联机要求所有已加载 MOD 一致（含纯表现/资源 MOD），
// 避免两端画面/资源不一致导致的视觉错位或本地表现差异。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Lawn.Modding
{
	public sealed class MultiplayerContentStamp
	{
		public string Protocol = MultiplayerProtocol.ProtocolId;
		public string GameVersion = MultiplayerProtocol.GameVersion;
		public string ModeId = string.Empty;
		public string ModeVersion = string.Empty;
		public string ModsDigest = string.Empty;

		public string ComputeDigest()
		{
			StringBuilder sb = new StringBuilder();
			sb.Append("pvz-mp-stamp/1\n");
			sb.Append(this.Protocol ?? string.Empty).Append('\n');
			sb.Append(this.GameVersion ?? string.Empty).Append('\n');
			sb.Append(this.ModeId ?? string.Empty).Append('\n');
			sb.Append(this.ModeVersion ?? string.Empty).Append('\n');
			sb.Append(this.ModsDigest ?? string.Empty);
			return MultiplayerProtocol.Sha256Hex(sb.ToString());
		}

		public JObject ToJObject()
		{
			JObject o = new JObject();
			o["protocol"] = this.Protocol ?? string.Empty;
			o["gameVersion"] = this.GameVersion ?? string.Empty;
			o["modeId"] = this.ModeId ?? string.Empty;
			o["modeVersion"] = this.ModeVersion ?? string.Empty;
			o["modsDigest"] = this.ModsDigest ?? string.Empty;
			o["digest"] = this.ComputeDigest();
			return o;
		}

		public static MultiplayerContentStamp FromJObject(JObject theObj)
		{
			MultiplayerContentStamp s = new MultiplayerContentStamp();
			if (theObj == null) return s;
			s.Protocol = MultiplayerJson.GetString(theObj, "protocol", string.Empty);
			s.GameVersion = MultiplayerJson.GetString(theObj, "gameVersion", string.Empty);
			s.ModeId = MultiplayerJson.GetString(theObj, "modeId", string.Empty);
			s.ModeVersion = MultiplayerJson.GetString(theObj, "modeVersion", string.Empty);
			s.ModsDigest = MultiplayerJson.GetString(theObj, "modsDigest", string.Empty);
			return s;
		}

		/// <summary>统计当前进程已加载的全部 MOD（按加载顺序）。</summary>
		public static string ComputeModsDigest()
		{
			StringBuilder sb = new StringBuilder();
			sb.Append("pvz-mp-mods/1\n");
			try
			{
				IReadOnlyList<ModInfo> loaded = ModLoader.LoadedMods;
				for (int i = 0; loaded != null && i < loaded.Count; i++)
				{
					ModInfo mod = loaded[i];
					if (mod == null) continue;
					string digest = string.Empty;
					try { digest = ModSaveContentFingerprint.ComputeModDigest(mod) ?? string.Empty; } catch { }
					sb.Append(mod.Id ?? string.Empty).Append('|')
						.Append(mod.Version ?? string.Empty).Append('|')
						.Append(mod.ContentHash ?? string.Empty).Append('|')
						.Append(digest).Append('\n');
				}
			}
			catch { }
			return MultiplayerProtocol.Sha256Hex(sb.ToString());
		}

		public static MultiplayerContentStamp Capture(string theModeId, string theModeVersion)
		{
			MultiplayerContentStamp s = new MultiplayerContentStamp();
			s.Protocol = MultiplayerProtocol.ProtocolId;
			try { s.GameVersion = Lawn.LawnApp.AppVersionNumber ?? string.Empty; } catch { s.GameVersion = string.Empty; }
			s.ModeId = theModeId ?? string.Empty;
			s.ModeVersion = string.IsNullOrEmpty(theModeVersion) ? "0.0.0" : theModeVersion;
			s.ModsDigest = ComputeModsDigest();
			return s;
		}

		public static bool Compare(MultiplayerContentStamp theLocal, MultiplayerContentStamp theRemote, out string theDetail)
		{
			theDetail = null;
			if (theLocal == null || theRemote == null) { theDetail = "内容指纹缺失"; return false; }
			List<string> diffs = new List<string>();
			if (!string.Equals(theLocal.Protocol, theRemote.Protocol, StringComparison.Ordinal))
				diffs.Add("协议版本 host=" + theLocal.Protocol + " client=" + theRemote.Protocol);
			if (!string.Equals(theLocal.GameVersion, theRemote.GameVersion, StringComparison.Ordinal))
				diffs.Add("游戏版本 host=" + theLocal.GameVersion + " client=" + theRemote.GameVersion);
			if (!string.Equals(theLocal.ModeId, theRemote.ModeId, StringComparison.Ordinal))
				diffs.Add("模式 host=" + theLocal.ModeId + " client=" + theRemote.ModeId);
			if (!string.Equals(theLocal.ModeVersion, theRemote.ModeVersion, StringComparison.Ordinal))
				diffs.Add("模式版本 host=" + theLocal.ModeVersion + " client=" + theRemote.ModeVersion);
			if (!string.Equals(theLocal.ModsDigest, theRemote.ModsDigest, StringComparison.Ordinal))
			{
				string h = (theLocal.ModsDigest ?? string.Empty);
				string c = (theRemote.ModsDigest ?? string.Empty);
				diffs.Add("已加载 MOD 集合不一致 host=" + (h.Length > 12 ? h.Substring(0, 12) : h) + " client=" + (c.Length > 12 ? c.Substring(0, 12) : c));
			}
			if (diffs.Count == 0) return true;
			theDetail = string.Join("; ", diffs.ToArray());
			return false;
		}
	}
}
