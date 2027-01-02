// ============================================================================
// 联机框架：局域网发现工具（UDP 广播信标 + 监听器）。
// * 不依赖游戏会话：房主在 Lobby/Running 期间周期广播一段短载荷（JSON 文本，含模式/名称/端口/人数）；
//   同局域网的客户端监听并得到“可加入房间”列表（含来源地址、载荷、最后出现时间）。
// * 仅使用一个固定 UDP 端口（默认 45231）；载荷上限 512 字节；所有 socket 异常被隔离并记录。
// * 不参与模拟与哈希；仅用于主菜单/HUD 的“局域网房间”列表与加入流程。
// ============================================================================
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Lawn.Modding
{
	/// <summary>局域网中发现的一个房间（由最后一次收到的信标决定；过期后自动消失）。</summary>
	public sealed class MultiplayerLanRoom
	{
		/// <summary>信标来源地址（房主 IP）。</summary>
		public string Address = string.Empty;
		/// <summary>信标载荷原文（通常为 JSON，例如 {"mode":...,"name":...,"port":...,"players":...}）。</summary>
		public string Payload = string.Empty;
		/// <summary>最后收到该信标的时间（Environment.TickCount64 毫秒）。</summary>
		public long LastSeenMs;
	}

	/// <summary>局域网信标/监听器的公共常量与载荷编解码辅助。</summary>
	public static class MultiplayerLanDiscovery
	{
		public const int DefaultPort = 45231;
		/// <summary>报文首行标签，用于丢弃无关 UDP 流量。</summary>
		public const string ProtocolTag = "pvz-mp-lan/1";
		public const int MaxPayloadBytes = 512;
		/// <summary>超过该时间未再收到信标则房间视为离线。</summary>
		public const int RoomTimeoutMs = 4000;

		internal static byte[] EncodeDatagram(string thePayload)
		{
			string payload = thePayload ?? string.Empty;
			if (payload.Length > MaxPayloadBytes) payload = payload.Substring(0, MaxPayloadBytes);
			return Encoding.UTF8.GetBytes(ProtocolTag + "\n" + payload);
		}

		internal static bool TryDecodeDatagram(byte[] theData, out string thePayload)
		{
			thePayload = null;
			if (theData == null || theData.Length == 0) return false;
			string text;
			try { text = Encoding.UTF8.GetString(theData); }
			catch { return false; }
			int nl = text.IndexOf('\n');
			if (nl <= 0) return false;
			if (!string.Equals(text.Substring(0, nl), ProtocolTag, StringComparison.Ordinal)) return false;
			string payload = text.Substring(nl + 1);
			if (payload.Length == 0 || payload.Length > MaxPayloadBytes) return false;
			thePayload = payload;
			return true;
		}
	}

	/// <summary>
	/// 房主侧：周期性向局域网广播一段载荷（可随时更新）。后台线程发送，Dispose/Stop 后停止。
	/// 同时会向 127.0.0.1 发一份，保证同机多进程（双开测试）也能互相发现。
	/// </summary>
	public sealed class MultiplayerLanBeacon : IDisposable
	{
		private readonly int mPort;
		private readonly int mIntervalMs;
		private readonly object mLock = new object();
		private UdpClient mClient;
		private Thread mThread;
		private volatile bool mRunning;
		private volatile string mPayload = string.Empty;

		public MultiplayerLanBeacon(int thePort = MultiplayerLanDiscovery.DefaultPort, string thePayload = null, int theIntervalMs = 1000)
		{
			this.mPort = thePort > 0 && thePort <= 65535 ? thePort : MultiplayerLanDiscovery.DefaultPort;
			this.mIntervalMs = theIntervalMs < 100 ? 100 : (theIntervalMs > 10000 ? 10000 : theIntervalMs);
			this.mPayload = thePayload ?? string.Empty;
		}

		public int Port { get { return this.mPort; } }

		/// <summary>当前广播载荷；可在运行中随时更新（线程安全）。</summary>
		public string Payload
		{
			get { return this.mPayload; }
			set { this.mPayload = value ?? string.Empty; }
		}

		public bool IsRunning { get { return this.mRunning; } }
		public int SentCount { get; private set; }

		public void Start()
		{
			lock (this.mLock)
			{
				if (this.mRunning) return;
				try
				{
					UdpClient client = new UdpClient();
					client.EnableBroadcast = true;
					this.mClient = client;
				}
				catch (Exception ex)
				{
					ModDiagnostics.Log("Multiplayer", "LAN 信标启动失败: " + ex.Message);
					this.mClient = null;
					return;
				}
				this.mRunning = true;
				this.mThread = new Thread(delegate() { this.Loop(); });
				this.mThread.IsBackground = true;
				this.mThread.Name = "mp_lan_beacon";
				this.mThread.Start();
			}
		}

		public void Stop()
		{
			Thread t;
			UdpClient c;
			lock (this.mLock)
			{
				if (!this.mRunning && this.mClient == null) return;
				this.mRunning = false;
				t = this.mThread;
				this.mThread = null;
				c = this.mClient;
				this.mClient = null;
			}
			try { if (c != null) c.Close(); } catch { }
			try { if (t != null && t != Thread.CurrentThread) t.Join(500); } catch { }
		}

		private void Loop()
		{
			while (this.mRunning)
			{
				this.SendOnce();
				for (int waited = 0; waited < this.mIntervalMs && this.mRunning; waited += 50)
				{
					try { Thread.Sleep(50); } catch { }
				}
			}
		}

		private void SendOnce()
		{
			UdpClient client;
			lock (this.mLock) { client = this.mClient; }
			if (client == null) return;
			byte[] data = MultiplayerLanDiscovery.EncodeDatagram(this.mPayload);
			bool any = false;
			try
			{
				client.Send(data, data.Length, new IPEndPoint(IPAddress.Broadcast, this.mPort));
				any = true;
			}
			catch (Exception ex)
			{
				try { ModDiagnostics.Log("Multiplayer", "LAN 广播发送失败: " + ex.Message); } catch { }
			}
			// 广播被环境禁用时仍保证同机多进程能互相发现。
			try
			{
				client.Send(data, data.Length, new IPEndPoint(IPAddress.Loopback, this.mPort));
				any = true;
			}
			catch (Exception ex)
			{
				if (!any) { try { ModDiagnostics.Log("Multiplayer", "LAN 信标发送失败: " + ex.Message); } catch { } }
			}
			if (any) this.SentCount++;
		}

		public void Dispose()
		{
			this.Stop();
		}
	}

	/// <summary>
	/// 客户端侧：监听局域网信标并维护房间列表（按来源地址去重，超时自动移除）。后台线程接收，Dispose 后停止。
	/// </summary>
	public sealed class MultiplayerLanBrowser : IDisposable
	{
		private readonly int mPort;
		private readonly object mLock = new object();
		private readonly Dictionary<string, MultiplayerLanRoom> mRooms = new Dictionary<string, MultiplayerLanRoom>(StringComparer.Ordinal);
		private UdpClient mClient;
		private Thread mThread;
		private volatile bool mRunning;
		private int mBoundPort;

		public MultiplayerLanBrowser(int thePort = MultiplayerLanDiscovery.DefaultPort)
		{
			this.mPort = thePort >= 0 && thePort <= 65535 ? thePort : MultiplayerLanDiscovery.DefaultPort;
		}

		/// <summary>实际绑定端口（构造传 0 时由系统分配，便于同机测试/避免冲突）。</summary>
		public int BoundPort { get { return this.mBoundPort; } }
		public bool IsRunning { get { return this.mRunning; } }
		public int ReceivedCount { get; private set; }

		public void Start()
		{
			lock (this.mLock)
			{
				if (this.mRunning) return;
				try
				{
					UdpClient client = new UdpClient();
					client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
					client.Client.Bind(new IPEndPoint(IPAddress.Any, this.mPort));
					client.Client.ReceiveTimeout = 500;
					this.mClient = client;
					this.mBoundPort = ((IPEndPoint)client.Client.LocalEndPoint).Port;
				}
				catch (Exception ex)
				{
					ModDiagnostics.Log("Multiplayer", "LAN 房间监听启动失败: " + ex.Message);
					try { if (this.mClient != null) this.mClient.Close(); } catch { }
					this.mClient = null;
					return;
				}
				this.mRunning = true;
				this.mThread = new Thread(delegate() { this.Loop(); });
				this.mThread.IsBackground = true;
				this.mThread.Name = "mp_lan_browser";
				this.mThread.Start();
			}
		}

		public void Stop()
		{
			Thread t;
			UdpClient c;
			lock (this.mLock)
			{
				if (!this.mRunning && this.mClient == null) return;
				this.mRunning = false;
				t = this.mThread;
				this.mThread = null;
				c = this.mClient;
				this.mClient = null;
			}
			try { if (c != null) c.Close(); } catch { }
			try { if (t != null && t != Thread.CurrentThread) t.Join(500); } catch { }
		}

		private void Loop()
		{
			while (this.mRunning)
			{
				UdpClient client;
				lock (this.mLock) { client = this.mClient; }
				if (client == null) break;
				try
				{
					IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
					byte[] data = client.Receive(ref remote);
					string payload;
					if (!MultiplayerLanDiscovery.TryDecodeDatagram(data, out payload)) continue;
					this.ReceivedCount++;
					this.AcceptBeacon(remote.Address != null ? remote.Address.ToString() : string.Empty, payload);
				}
				catch (SocketException)
				{
					// 超时或关闭：回到循环条件检查
				}
				catch (ObjectDisposedException) { break; }
				catch (Exception ex)
				{
					try { ModDiagnostics.Log("Multiplayer", "LAN 房间监听异常: " + ex.Message); } catch { }
				}
			}
		}

		private void AcceptBeacon(string theAddress, string thePayload)
		{
			long now = Environment.TickCount64;
			string address = string.IsNullOrEmpty(theAddress) ? "?" : theAddress;
			lock (this.mLock)
			{
				MultiplayerLanRoom room;
				if (!this.mRooms.TryGetValue(address, out room) || room == null)
				{
					room = new MultiplayerLanRoom();
					room.Address = address;
					this.mRooms[address] = room;
				}
				room.Payload = thePayload;
				room.LastSeenMs = now;
			}
		}

		/// <summary>当前在线房间快照（未超时，按来源地址排序）。</summary>
		public MultiplayerLanRoom[] Rooms
		{
			get
			{
				long now = Environment.TickCount64;
				List<MultiplayerLanRoom> list = new List<MultiplayerLanRoom>();
				lock (this.mLock)
				{
					List<string> stale = null;
					foreach (KeyValuePair<string, MultiplayerLanRoom> kv in this.mRooms)
					{
						MultiplayerLanRoom room = kv.Value;
						if (room == null) continue;
						if (now - room.LastSeenMs > MultiplayerLanDiscovery.RoomTimeoutMs)
						{
							if (stale == null) stale = new List<string>();
							stale.Add(kv.Key);
							continue;
						}
						MultiplayerLanRoom copy = new MultiplayerLanRoom();
						copy.Address = room.Address;
						copy.Payload = room.Payload;
						copy.LastSeenMs = room.LastSeenMs;
						list.Add(copy);
					}
					if (stale != null) for (int i = 0; i < stale.Count; i++) this.mRooms.Remove(stale[i]);
				}
				list.Sort(delegate(MultiplayerLanRoom a, MultiplayerLanRoom b) { return string.CompareOrdinal(a.Address, b.Address); });
				return list.ToArray();
			}
		}

		public void Dispose()
		{
			this.Stop();
		}
	}
}
