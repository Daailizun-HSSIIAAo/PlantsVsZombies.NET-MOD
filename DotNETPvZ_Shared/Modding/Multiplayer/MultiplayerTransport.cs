// ============================================================================
// 联机框架：传输抽象与内置实现（Loopback / TCP 直连）。
// * 连接只负责可靠、有序地收发字节帧；不关心玩法、协议语义。
// * 接收采用“拉取 + 轮询关闭状态”模型（TryReceive / CloseReason），
//   会话在 Update() 中按顺序处理，避免后台线程回调导致状态机竞态。
// * 发送为有界队列非阻塞入队；队列满/连接已关闭返回 false（由上层处理背压）。
// ============================================================================
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Lawn.Modding
{
	public enum MultiplayerDisconnectReason
	{
		None = 0,
		LocalClosed,
		RemoteClosed,
		HostClosed,
		ConnectionFailed,
		Timeout,
		ProtocolError,
		Kicked,
		Replaced,
		SessionEnded,
		Backpressure,
		TransportError
	}

	public sealed class MultiplayerEndpointOptions
	{
		/// <summary>监听/连接地址："127.0.0.1"、"0.0.0.0"、"*"、"localhost" 或主机名。</summary>
		public string Address = "127.0.0.1";
		/// <summary>端口；监听时 0 表示由系统分配临时端口（实际端口见 IMultiplayerListener.Port / session.LocalPort）。</summary>
		public int Port;
		public int ConnectTimeoutMs = 5000;
		public int SendQueueCapacity = 512;
		public int MaxQueuedInbound = 4096;
		public int MaxFrameBytes = MultiplayerProtocol.MaxPayloadBytes;
		/// <summary>Loopback 通道名（同一进程内相同通道的监听者与连接者配对）。</summary>
		public string Channel = "default";
	}

	public interface IMultiplayerConnection : IDisposable
	{
		string RemoteEndpoint { get; }
		bool IsOpen { get; }
		MultiplayerDisconnectReason CloseReason { get; }
		string CloseDetail { get; }
		/// <summary>把一帧负载入队发送（可靠有序）；队列满/超限/已关闭返回 false。</summary>
		bool Send(byte[] thePayload);
		/// <summary>取出一个已接收的完整帧（按到达顺序）。</summary>
		bool TryReceive(out byte[] thePayload);
		void Close(MultiplayerDisconnectReason theReason, string theDetail = null);
	}

	public interface IMultiplayerListener : IDisposable
	{
		int Port { get; }
		string Endpoint { get; }
		/// <summary>等待下一个连接；可用 CancellationToken 取消。连接返回前到达的数据会在连接内排队，不会丢失。</summary>
		Task<IMultiplayerConnection> AcceptAsync(CancellationToken theCt);
		void Close();
	}

	public interface IMultiplayerTransport
	{
		string Id { get; }
		Task<IMultiplayerListener> ListenAsync(MultiplayerEndpointOptions theOptions, CancellationToken theCt);
		Task<IMultiplayerConnection> ConnectAsync(MultiplayerEndpointOptions theOptions, CancellationToken theCt);
	}

	/// <summary>传输注册表：内置 loopback / tcp；MOD 可注册自定义传输（id 必须以 "&lt;owner&gt;:" 开头）。</summary>
	public static class MultiplayerTransports
	{
		private sealed class Entry
		{
			public string Id;
			public string OwnerId;
			public IMultiplayerTransport Transport;
		}

		private static readonly object sLock = new object();
		private static readonly List<Entry> sTransports = new List<Entry>();
		private static readonly LoopbackTransport sLoopback = new LoopbackTransport();
		private static readonly TcpTransport sTcp = new TcpTransport();

		internal static IMultiplayerTransport Resolve(string theId)
		{
			if (string.IsNullOrEmpty(theId)) return null;
			if (string.Equals(theId, LoopbackTransport.TransportId, StringComparison.OrdinalIgnoreCase)) return sLoopback;
			if (string.Equals(theId, TcpTransport.TransportId, StringComparison.OrdinalIgnoreCase)) return sTcp;
			lock (sLock)
			{
				for (int i = 0; i < sTransports.Count; i++)
					if (string.Equals(sTransports[i].Id, theId, StringComparison.OrdinalIgnoreCase)) return sTransports[i].Transport;
			}
			return null;
		}

		internal static bool Register(string theOwnerId, IMultiplayerTransport theTransport, out string theError)
		{
			theError = null;
			if (theTransport == null) { theError = "传输对象为空"; return false; }
			string id = theTransport.Id ?? string.Empty;
			if (string.IsNullOrWhiteSpace(id) || id.Length > 64) { theError = "传输 Id 非法"; return false; }
			if (string.Equals(id, LoopbackTransport.TransportId, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(id, TcpTransport.TransportId, StringComparison.OrdinalIgnoreCase))
			{
				theError = "传输 Id 与内置传输冲突: " + id;
				return false;
			}
			int colon = id.IndexOf(':');
			if (colon <= 0 || colon >= id.Length - 1) { theError = "自定义传输 Id 必须为 <owner>:<name> 形式"; return false; }
			string prefix = id.Substring(0, colon);
			if (!string.Equals(prefix, theOwnerId, StringComparison.OrdinalIgnoreCase))
			{
				theError = "传输 Id 命名空间不属于当前 MOD: " + id;
				return false;
			}
			lock (sLock)
			{
				for (int i = 0; i < sTransports.Count; i++)
				{
					if (!string.Equals(sTransports[i].Id, id, StringComparison.OrdinalIgnoreCase)) continue;
					if (!string.Equals(sTransports[i].OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase))
					{
						theError = "传输 Id 已被其他 MOD 注册: " + id;
						return false;
					}
					sTransports[i].Transport = theTransport;
					return true;
				}
				sTransports.Add(new Entry { Id = id, OwnerId = theOwnerId, Transport = theTransport });
			}
			return true;
		}

		internal static int RemoveByOwner(string theOwnerId)
		{
			if (string.IsNullOrEmpty(theOwnerId)) return 0;
			lock (sLock)
			{
				int removed = 0;
				for (int i = sTransports.Count - 1; i >= 0; i--)
				{
					if (string.Equals(sTransports[i].OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase)) { sTransports.RemoveAt(i); removed++; }
				}
				return removed;
			}
		}

		public static string[] GetIds()
		{
			List<string> ids = new List<string> { LoopbackTransport.TransportId, TcpTransport.TransportId };
			lock (sLock) { for (int i = 0; i < sTransports.Count; i++) ids.Add(sTransports[i].Id); }
			return ids.ToArray();
		}
	}

	// ============================================================================
	// Loopback：同进程内存传输（用于自检、本地分屏/演示、协议单元测试）。
	// ============================================================================
	public sealed class LoopbackTransport : IMultiplayerTransport
	{
		public const string TransportId = "loopback";
		private static readonly object sLock = new object();
		private static readonly Dictionary<string, LoopbackListener> sListeners = new Dictionary<string, LoopbackListener>(StringComparer.Ordinal);

		public string Id { get { return TransportId; } }

		private static string ChannelKey(MultiplayerEndpointOptions theOptions)
		{
			string channel = theOptions != null && !string.IsNullOrEmpty(theOptions.Channel) ? theOptions.Channel : "default";
			return channel;
		}

		public Task<IMultiplayerListener> ListenAsync(MultiplayerEndpointOptions theOptions, CancellationToken theCt)
		{
			theOptions = theOptions ?? new MultiplayerEndpointOptions();
			string key = ChannelKey(theOptions);
			LoopbackListener listener = new LoopbackListener(key, theOptions);
			lock (sLock)
			{
				LoopbackListener existing;
				if (sListeners.TryGetValue(key, out existing) && existing != null && !existing.IsClosed)
					throw new InvalidOperationException("Loopback 通道已被占用: " + key);
				sListeners[key] = listener;
			}
			return Task.FromResult<IMultiplayerListener>(listener);
		}

		public Task<IMultiplayerConnection> ConnectAsync(MultiplayerEndpointOptions theOptions, CancellationToken theCt)
		{
			theOptions = theOptions ?? new MultiplayerEndpointOptions();
			string key = ChannelKey(theOptions);
			LoopbackListener listener;
			lock (sLock)
			{
				if (!sListeners.TryGetValue(key, out listener) || listener == null || listener.IsClosed)
					throw new InvalidOperationException("Loopback 通道没有监听者: " + key);
			}
			return Task.FromResult<IMultiplayerConnection>(listener.PairClient(theOptions));
		}

		internal static int ActiveListenerCount
		{
			get { lock (sLock) { int n = 0; foreach (LoopbackListener l in sListeners.Values) if (l != null && !l.IsClosed) n++; return n; } }
		}

		internal static LoopbackListener FindListener(string theChannel)
		{
			lock (sLock)
			{
				LoopbackListener l;
				return sListeners.TryGetValue(theChannel ?? "default", out l) && l != null && !l.IsClosed ? l : null;
			}
		}

		private static void Unregister(string theKey, LoopbackListener theListener)
		{
			lock (sLock)
			{
				LoopbackListener current;
				if (sListeners.TryGetValue(theKey, out current) && ReferenceEquals(current, theListener)) sListeners.Remove(theKey);
			}
		}

		internal sealed class LoopbackListener : IMultiplayerListener
		{
			private readonly string mKey;
			private readonly MultiplayerEndpointOptions mOptions;
			private readonly Queue<LoopbackConnection> mPending = new Queue<LoopbackConnection>();
			private TaskCompletionSource<IMultiplayerConnection> mWaiter;
			private bool mClosed;

			public LoopbackListener(string theKey, MultiplayerEndpointOptions theOptions)
			{
				this.mKey = theKey;
				this.mOptions = theOptions;
			}

			public bool IsClosed { get { lock (this.mPending) return this.mClosed; } }
			public int Port { get { return 1; } }
			public string Endpoint { get { return "loopback:" + this.mKey; } }

			public IMultiplayerConnection PairClient(MultiplayerEndpointOptions theOptions)
			{
				int maxFrame = theOptions != null ? theOptions.MaxFrameBytes : MultiplayerProtocol.MaxPayloadBytes;
				int capacity = theOptions != null ? theOptions.SendQueueCapacity : 512;
				int maxInbound = theOptions != null ? theOptions.MaxQueuedInbound : 4096;
				LoopbackConnection a = new LoopbackConnection("loopback-host:" + this.mKey, maxFrame, capacity, maxInbound);
				LoopbackConnection b = new LoopbackConnection("loopback-peer:" + this.mKey, maxFrame, capacity, maxInbound);
				a.PairWith(b);
				b.PairWith(a);
				lock (this.mPending)
				{
					if (this.mClosed)
					{
						a.Close(MultiplayerDisconnectReason.HostClosed, "listener closed");
						b.Close(MultiplayerDisconnectReason.HostClosed, "listener closed");
						throw new InvalidOperationException("Loopback 监听已关闭: " + this.mKey);
					}
					if (this.mWaiter != null)
					{
						TaskCompletionSource<IMultiplayerConnection> waiter = this.mWaiter;
						this.mWaiter = null;
						waiter.TrySetResult(a);
					}
					else
					{
						this.mPending.Enqueue(a);
					}
				}
				return b;
			}

			public Task<IMultiplayerConnection> AcceptAsync(CancellationToken theCt)
			{
				TaskCompletionSource<IMultiplayerConnection> tcs;
				lock (this.mPending)
				{
					if (this.mClosed) return Task.FromCanceled<IMultiplayerConnection>(new CancellationToken(true));
					if (this.mPending.Count > 0) return Task.FromResult<IMultiplayerConnection>(this.mPending.Dequeue());
					tcs = new TaskCompletionSource<IMultiplayerConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
					this.mWaiter = tcs;
				}
				if (theCt.CanBeCanceled)
				{
					theCt.Register(delegate
					{
						tcs.TrySetCanceled();
					});
				}
				return tcs.Task;
			}

			public void Close()
			{
				Queue<LoopbackConnection> toClose = new Queue<LoopbackConnection>();
				TaskCompletionSource<IMultiplayerConnection> waiter = null;
				lock (this.mPending)
				{
					if (this.mClosed) return;
					this.mClosed = true;
					while (this.mPending.Count > 0) toClose.Enqueue(this.mPending.Dequeue());
					waiter = this.mWaiter;
					this.mWaiter = null;
				}
				LoopbackTransport.Unregister(this.mKey, this);
				while (toClose.Count > 0) toClose.Dequeue().Close(MultiplayerDisconnectReason.HostClosed, "listener closed");
				if (waiter != null) waiter.TrySetCanceled();
			}

			public void Dispose() { this.Close(); }
		}

		internal sealed class LoopbackConnection : IMultiplayerConnection
		{
			private readonly string mRemote;
			private readonly int mMaxFrameBytes;
			private readonly int mCapacity;
			private readonly int mMaxInbound;
			private readonly ConcurrentQueue<byte[]> mInbound = new ConcurrentQueue<byte[]>();
			private LoopbackConnection mPeer;
			private int mClosed;
			private volatile MultiplayerDisconnectReason mCloseReason;
			private volatile string mCloseDetail;

			public LoopbackConnection(string theRemote, int theMaxFrameBytes, int theCapacity, int theMaxInbound)
			{
				this.mRemote = theRemote;
				this.mMaxFrameBytes = Math.Max(64, theMaxFrameBytes);
				this.mCapacity = Math.Max(1, theCapacity);
				this.mMaxInbound = Math.Max(16, theMaxInbound);
			}

			public void PairWith(LoopbackConnection thePeer) { this.mPeer = thePeer; }

			public string RemoteEndpoint { get { return this.mRemote; } }
			public bool IsOpen { get { return Volatile.Read(ref this.mClosed) == 0; } }
			public MultiplayerDisconnectReason CloseReason { get { return this.mCloseReason; } }
			public string CloseDetail { get { return this.mCloseDetail; } }

			public bool Send(byte[] thePayload)
			{
				if (thePayload == null || thePayload.Length <= 0 || thePayload.Length > this.mMaxFrameBytes) return false;
				if (!this.IsOpen) return false;
				LoopbackConnection peer = this.mPeer;
				if (peer == null || !peer.IsOpen) return false;
				if (peer.mInbound.Count >= peer.mMaxInbound) return false;
				peer.mInbound.Enqueue(thePayload);
				return true;
			}

			public bool TryReceive(out byte[] thePayload)
			{
				return this.mInbound.TryDequeue(out thePayload);
			}

			public void Close(MultiplayerDisconnectReason theReason, string theDetail = null)
			{
				if (Interlocked.Exchange(ref this.mClosed, 1) != 0) return;
				this.mCloseReason = theReason;
				this.mCloseDetail = theDetail;
				LoopbackConnection peer = this.mPeer;
				if (peer != null && Volatile.Read(ref peer.mClosed) == 0)
				{
					MultiplayerDisconnectReason peerReason = theReason == MultiplayerDisconnectReason.LocalClosed ? MultiplayerDisconnectReason.RemoteClosed : theReason;
					peer.CloseFromPeer(peerReason, theDetail);
				}
			}

			private void CloseFromPeer(MultiplayerDisconnectReason theReason, string theDetail)
			{
				if (Interlocked.Exchange(ref this.mClosed, 1) != 0) return;
				this.mCloseReason = theReason;
				this.mCloseDetail = theDetail;
			}

			public void Dispose() { this.Close(MultiplayerDisconnectReason.LocalClosed, "disposed"); }
		}
	}

	// ============================================================================
	// TCP 直连：监听/连接 + 4 字节大端长度帧；房主监听，客户端连接。
	// ============================================================================
	public sealed class TcpTransport : IMultiplayerTransport
	{
		public const string TransportId = "tcp";
		public string Id { get { return TransportId; } }

		private static IPAddress ResolveBindAddress(string theAddress)
		{
			if (string.IsNullOrWhiteSpace(theAddress) || theAddress == "*" || theAddress == "0.0.0.0" || theAddress == "any") return IPAddress.Any;
			if (string.Equals(theAddress, "localhost", StringComparison.OrdinalIgnoreCase)) return IPAddress.Loopback;
			IPAddress parsed;
			if (IPAddress.TryParse(theAddress, out parsed)) return parsed;
			IPAddress[] resolved = Dns.GetHostAddresses(theAddress);
			if (resolved == null || resolved.Length == 0) throw new InvalidOperationException("无法解析监听地址: " + theAddress);
			for (int i = 0; i < resolved.Length; i++) if (resolved[i].AddressFamily == AddressFamily.InterNetwork) return resolved[i];
			return resolved[0];
		}

		public Task<IMultiplayerListener> ListenAsync(MultiplayerEndpointOptions theOptions, CancellationToken theCt)
		{
			theOptions = theOptions ?? new MultiplayerEndpointOptions();
			IPAddress bind = ResolveBindAddress(theOptions.Address);
			TcpListener listener = new TcpListener(bind, theOptions.Port);
			listener.Start(16);
			int actualPort = ((IPEndPoint)listener.LocalEndpoint).Port;
			TcpListenerHandle handle = new TcpListenerHandle(listener, actualPort, theOptions);
			return Task.FromResult<IMultiplayerListener>(handle);
		}

		public async Task<IMultiplayerConnection> ConnectAsync(MultiplayerEndpointOptions theOptions, CancellationToken theCt)
		{
			theOptions = theOptions ?? new MultiplayerEndpointOptions();
			string host = string.IsNullOrWhiteSpace(theOptions.Address) ? "127.0.0.1" : theOptions.Address;
			if (string.Equals(host, "*", StringComparison.OrdinalIgnoreCase) || host == "0.0.0.0") host = "127.0.0.1";
			TcpClient client = new TcpClient();
			using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(theCt))
			{
				timeout.CancelAfter(Math.Max(100, theOptions.ConnectTimeoutMs));
				try
				{
					await client.ConnectAsync(host, theOptions.Port, timeout.Token).ConfigureAwait(false);
				}
				catch
				{
					try { client.Dispose(); } catch { }
					throw;
				}
			}
			try { client.NoDelay = true; } catch { }
			TcpConnection conn = new TcpConnection(client, host + ":" + theOptions.Port, theOptions);
			return conn;
		}

		private sealed class TcpListenerHandle : IMultiplayerListener
		{
			private readonly TcpListener mListener;
			private readonly int mPort;
			private readonly MultiplayerEndpointOptions mOptions;
			private volatile bool mClosed;

			public TcpListenerHandle(TcpListener theListener, int thePort, MultiplayerEndpointOptions theOptions)
			{
				this.mListener = theListener;
				this.mPort = thePort;
				this.mOptions = theOptions;
			}

			public int Port { get { return this.mPort; } }
			public string Endpoint { get { return "tcp:" + this.mPort; } }

			public async Task<IMultiplayerConnection> AcceptAsync(CancellationToken theCt)
			{
				if (this.mClosed) throw new ObjectDisposedException("TcpListener");
				TcpClient client = await this.mListener.AcceptTcpClientAsync(theCt).ConfigureAwait(false);
				try { client.NoDelay = true; } catch { }
				string remote = SafeRemote(client);
				return new TcpConnection(client, remote, this.mOptions);
			}

			private static string SafeRemote(TcpClient theClient)
			{
				try { return theClient.Client != null && theClient.Client.RemoteEndPoint != null ? theClient.Client.RemoteEndPoint.ToString() : "tcp"; }
				catch { return "tcp"; }
			}

			public void Close()
			{
				if (this.mClosed) return;
				this.mClosed = true;
				try { this.mListener.Stop(); } catch { }
			}

			public void Dispose() { this.Close(); }
		}

		private sealed class TcpConnection : IMultiplayerConnection
		{
			private readonly TcpClient mClient;
			private readonly string mRemote;
			private readonly NetworkStream mStream;
			private readonly int mMaxFrameBytes;
			private readonly Channel<byte[]> mOutbound;
			private readonly ConcurrentQueue<byte[]> mInbound = new ConcurrentQueue<byte[]>();
			private readonly CancellationTokenSource mCts = new CancellationTokenSource();
			private readonly int mMaxInbound;
			private int mClosed;
			private volatile MultiplayerDisconnectReason mCloseReason;
			private volatile string mCloseDetail;

			public TcpConnection(TcpClient theClient, string theRemote, MultiplayerEndpointOptions theOptions)
			{
				this.mClient = theClient;
				this.mRemote = theRemote ?? "tcp";
				this.mStream = theClient.GetStream();
				this.mMaxFrameBytes = Math.Max(64, theOptions != null ? theOptions.MaxFrameBytes : MultiplayerProtocol.MaxPayloadBytes);
				int capacity = Math.Max(1, theOptions != null ? theOptions.SendQueueCapacity : 512);
				this.mMaxInbound = Math.Max(16, theOptions != null ? theOptions.MaxQueuedInbound : 4096);
				this.mOutbound = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(capacity)
				{
					SingleReader = true,
					SingleWriter = false,
					FullMode = BoundedChannelFullMode.Wait
				});
				Task.Run((Func<Task>)this.ReadLoop);
				Task.Run((Func<Task>)this.WriteLoop);
			}

			public string RemoteEndpoint { get { return this.mRemote; } }
			public bool IsOpen { get { return Volatile.Read(ref this.mClosed) == 0; } }
			public MultiplayerDisconnectReason CloseReason { get { return this.mCloseReason; } }
			public string CloseDetail { get { return this.mCloseDetail; } }

			public bool Send(byte[] thePayload)
			{
				if (thePayload == null || thePayload.Length <= 0 || thePayload.Length > this.mMaxFrameBytes) return false;
				if (!this.IsOpen) return false;
				return this.mOutbound.Writer.TryWrite(thePayload);
			}

			public bool TryReceive(out byte[] thePayload)
			{
				return this.mInbound.TryDequeue(out thePayload);
			}

			private async Task ReadLoop()
			{
				try
				{
					while (!this.mCts.IsCancellationRequested)
					{
						string error;
						byte[] payload = MultiplayerProtocol.ReadFrame(this.mStream, this.mMaxFrameBytes, out error);
						if (payload == null)
						{
							MultiplayerDisconnectReason reason = error == "eof" ? MultiplayerDisconnectReason.RemoteClosed : MultiplayerDisconnectReason.ProtocolError;
							this.CloseInternal(reason, error ?? "read_failed");
							return;
						}
						if (this.mInbound.Count >= this.mMaxInbound)
						{
							this.CloseInternal(MultiplayerDisconnectReason.Backpressure, "inbound queue full");
							return;
						}
						this.mInbound.Enqueue(payload);
					}
				}
				catch (Exception ex)
				{
					this.CloseInternal(MultiplayerDisconnectReason.TransportError, ex.Message);
				}
			}

			private async Task WriteLoop()
			{
				try
				{
					ChannelReader<byte[]> reader = this.mOutbound.Reader;
					while (await reader.WaitToReadAsync(this.mCts.Token).ConfigureAwait(false))
					{
						byte[] payload;
						while (reader.TryRead(out payload))
						{
							byte[] frame = MultiplayerProtocol.EncodeFrame(payload);
							await this.mStream.WriteAsync(frame, 0, frame.Length, this.mCts.Token).ConfigureAwait(false);
							await this.mStream.FlushAsync(this.mCts.Token).ConfigureAwait(false);
						}
					}
				}
				catch
				{
					this.CloseInternal(MultiplayerDisconnectReason.TransportError, "write_failed");
				}
			}

			private void CloseInternal(MultiplayerDisconnectReason theReason, string theDetail)
			{
				if (Interlocked.Exchange(ref this.mClosed, 1) != 0) return;
				this.mCloseReason = theReason;
				this.mCloseDetail = theDetail;
				try { this.mCts.Cancel(); } catch { }
				try { this.mOutbound.Writer.TryComplete(); } catch { }
				try { this.mStream.Dispose(); } catch { }
				try { this.mClient.Dispose(); } catch { }
			}

			public void Close(MultiplayerDisconnectReason theReason, string theDetail = null)
			{
				this.CloseInternal(theReason, theDetail);
			}

			public void Dispose() { this.Close(MultiplayerDisconnectReason.LocalClosed, "disposed"); }
		}
	}
}
