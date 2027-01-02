extern alias NVorbisDecode;
using System;
using System.IO;
using Microsoft.Xna.Framework.Audio;
using VorbisReader = NVorbisDecode::NVorbis.VorbisReader;

namespace Sexy
{
	/// <summary>
	/// 原版音乐播放接口。
	/// 不再依赖 XNA MediaPlayer：WindowsDX 的 Media Foundation 在系统未安装 OGG 解码器时
	/// 会以 0xC00D36C4 拒绝所有 Content/music/*.ogg，DesktopGL 行为也不一致。
	/// 现改为直接读取内容目录中的 OGG，用 NVorbis 流式解码为 16 位 PCM 并经
	/// DynamicSoundEffectInstance 排队播放（首块即播、按帧补缓冲，支持循环/暂停/音量/静音），
	/// 同时保留旧的 Content/music_wav/*.wav 回退路径。
	/// </summary>
	internal class XNAMusicInterface : MusicInterface
	{
		private sealed class SongEntry
		{
			public string Name;
			public string OggPath;
			public string WavFallbackPath;
		}

		private sealed class StreamPlayback
		{
			public string Name;
			public string OggPath;
			public VorbisReader Reader;
			public DynamicSoundEffectInstance Instance;
			public bool Loop;
			public bool Ended;
			public bool Wrapped;
			public int Channels;
			public int SampleRate;
			public int FramesPerChunk;
			public float[] FloatBuffer;
		}

		private const int ChunkFrames = 8192;
		private const int TargetPendingBuffers = 10;
		private const int MaxSubmitsPerUpdate = 2;

		private readonly string mContentRoot;
		private readonly SongEntry[] mSongs = new SongEntry[XNAMusicInterfaceConstants.MAX_SONGS];
		private StreamPlayback mPlayback;
		private SoundEffect mWavEffect;
		private SoundEffectInstance mWavInstance;
		private int mCurrentSong;
		private float mVolume;
		private bool mEnabled;

		public XNAMusicInterface(SexyAppBase theApp)
		{
			MusicInterface.USER_MUSIC_PLAYING = false;
			this.mContentRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Content");
			this.mCurrentSong = -1;
			this.mPlayback = null;
			this.mWavEffect = null;
			this.mWavInstance = null;
			this.mVolume = 0.85f;
			this.mEnabled = true;
			this.isStopped = true;
		}

		public override void Dispose()
		{
			this.UnloadAllMusic();
			base.Dispose();
		}

		public override void Enable(bool enable)
		{
			this.mEnabled = enable;
			this.ApplyVolume();
		}

		public override bool LoadMusic(int theSongId, string theFileName)
		{
			if (theSongId < 0 || theSongId >= this.mSongs.Length)
			{
				return false;
			}
			string asset = (theFileName ?? string.Empty).Replace('\\', '/').TrimStart('/');
			string basePath = Path.Combine(this.mContentRoot, asset.Replace('/', Path.DirectorySeparatorChar));
			string oggPath = basePath + ".ogg";
			string wavFallbackPath = null;
			if (asset.StartsWith("music/", StringComparison.OrdinalIgnoreCase))
			{
				wavFallbackPath = Path.Combine(this.mContentRoot,
					("music_wav/" + asset.Substring("music/".Length)).Replace('/', Path.DirectorySeparatorChar)) + ".wav";
			}
			string oggError;
			if (File.Exists(oggPath))
			{
				try
				{
					using (VorbisReader reader = new VorbisReader(oggPath))
					{
						if (reader.Channels <= 0 || reader.SampleRate <= 0)
						{
							throw new InvalidDataException("invalid ogg stream");
						}
					}
					this.mSongs[theSongId] = new SongEntry { Name = asset, OggPath = oggPath, WavFallbackPath = wavFallbackPath };
					return true;
				}
				catch (Exception ex)
				{
					oggError = ex.GetType().Name + ": " + ex.Message;
				}
			}
			else
			{
				oggError = "file not found: " + oggPath;
			}
			bool fallbackExists = wavFallbackPath != null && File.Exists(wavFallbackPath);
			if (fallbackExists)
			{
				this.mSongs[theSongId] = new SongEntry { Name = asset, OggPath = null, WavFallbackPath = wavFallbackPath };
				return true;
			}
			this.mSongs[theSongId] = null;
			LogMusic(asset + " -> " + oggError + " ; fallback -> "
				+ (wavFallbackPath == null ? "no fallback path" : (fallbackExists ? "ok" : "file not found: " + wavFallbackPath)));
			return false;
		}

		public override void PlayMusic(int theSongid, int offset, float fadeOutSeconds, float fadeinSeconds, bool loop)
		{
			if (MusicInterface.USER_MUSIC_PLAYING)
			{
				return;
			}
			if (theSongid < 0 || theSongid >= this.mSongs.Length)
			{
				this.StopMusic(0f);
				return;
			}
			SoundEffectInstance active = this.ActiveInstance;
			if (theSongid == this.mCurrentSong && active != null && active.State == SoundState.Playing)
			{
				return;
			}
			SongEntry entry = this.mSongs[theSongid];
			if (entry == null)
			{
				this.StopMusic(0f);
				return;
			}
			this.StopCurrent();
			this.mCurrentSong = -1;
			try
			{
				if (entry.OggPath != null && File.Exists(entry.OggPath))
				{
					long start = Environment.TickCount64;
					StreamPlayback playback = CreateOggPlayback(entry, loop);
					long firstChunkMs = Environment.TickCount64 - start;
					if (playback == null)
					{
						LogMusic("play failed for " + entry.Name + ": unable to start ogg stream");
						return;
					}
					this.mPlayback = playback;
					this.mCurrentSong = theSongid;
					this.isStopped = false;
					this.ApplyVolume();
					playback.Instance.Play();
					LogMusic("play ok " + entry.Name + " (" + playback.Instance.State + ", firstChunk=" + firstChunkMs
						+ "ms, " + playback.Channels + "ch@" + playback.SampleRate + "Hz)");
					return;
				}
				if (entry.WavFallbackPath != null && File.Exists(entry.WavFallbackPath))
				{
					using (FileStream fs = File.OpenRead(entry.WavFallbackPath))
					{
						SoundEffect effect = SoundEffect.FromStream(fs);
						if (effect == null)
						{
							LogMusic("play failed for " + entry.Name + ": unable to decode wav fallback");
							return;
						}
						SoundEffectInstance instance = effect.CreateInstance();
						instance.IsLooped = loop;
						this.mWavEffect = effect;
						this.mWavInstance = instance;
						this.mCurrentSong = theSongid;
						this.isStopped = false;
						this.ApplyVolume();
						instance.Play();
						LogMusic("play ok " + entry.Name + " (wav fallback, " + instance.State + ")");
					}
					return;
				}
				LogMusic("play failed for " + entry.Name + ": file not found");
			}
			catch (Exception ex)
			{
				LogMusic("play failed for " + entry.Name + ": " + ex.GetType().Name + ": " + ex.Message);
				this.StopCurrent();
				this.mCurrentSong = -1;
			}
		}

		public override void StopMusic(float fadeOutSeconds)
		{
			this.mCurrentSong = -1;
			this.isStopped = true;
			this.StopCurrent();
		}

		public override void PauseMusic()
		{
			SoundEffectInstance instance = this.ActiveInstance;
			if (instance != null)
			{
				try
				{
					if (instance.State == SoundState.Playing)
					{
						instance.Pause();
					}
				}
				catch { }
			}
		}

		public override void ResumeMusic()
		{
			if (this.isStopped)
			{
				return;
			}
			SoundEffectInstance instance = this.ActiveInstance;
			if (instance != null)
			{
				try
				{
					if (instance.State == SoundState.Paused)
					{
						instance.Resume();
					}
				}
				catch { }
			}
			this.isStopped = false;
		}

		public override void UnloadMusic(int theSongId)
		{
			if (theSongId < 0 || theSongId >= this.mSongs.Length)
			{
				return;
			}
			if (theSongId == this.mCurrentSong)
			{
				this.StopMusic(0f);
			}
			this.mSongs[theSongId] = null;
		}

		public override void UnloadAllMusic()
		{
			this.StopMusic(0f);
			for (int i = 0; i < this.mSongs.Length; i++)
			{
				this.mSongs[i] = null;
			}
		}

		public override bool IsPlaying(int theSongId)
		{
			if (this.mCurrentSong != theSongId)
			{
				return false;
			}
			SoundEffectInstance instance = this.ActiveInstance;
			if (instance == null)
			{
				return false;
			}
			try
			{
				SoundState state = instance.State;
				return state == SoundState.Playing || state == SoundState.Paused;
			}
			catch
			{
				return false;
			}
		}

		public override void SetVolume(float theVolume)
		{
			if (float.IsNaN(theVolume))
			{
				return;
			}
			this.mVolume = Math.Max(0f, Math.Min(1f, theVolume));
			this.ApplyVolume();
		}

		public override float GetVolume()
		{
			return this.mVolume;
		}

		public override void Update()
		{
			StreamPlayback playback = this.mPlayback;
			if (playback == null)
			{
				return;
			}
			try
			{
				if (playback.Instance.State == SoundState.Stopped)
				{
					if (playback.Ended)
					{
						this.StopMusic(0f);
						return;
					}
					// 缓冲欠载导致实例停止（例如主线程长时间卡顿）：补缓冲后重新启动。
					int restarted = 0;
					while (!playback.Ended && restarted < TargetPendingBuffers)
					{
						if (!SubmitNextChunk(playback))
						{
							break;
						}
						restarted++;
					}
					if (restarted > 0)
					{
						this.ApplyVolume();
						playback.Instance.Play();
						LogMusic("restart " + playback.Name + " (buffers=" + restarted + ")");
					}
					return;
				}
				int guard = 0;
				while (!playback.Ended
					&& playback.Instance.PendingBufferCount < TargetPendingBuffers
					&& guard < MaxSubmitsPerUpdate)
				{
					guard++;
					if (!SubmitNextChunk(playback))
					{
						break;
					}
				}
			}
			catch (Exception ex)
			{
				LogMusic("stream failed for " + playback.Name + ": " + ex.GetType().Name + ": " + ex.Message);
				this.StopMusic(0f);
			}
		}

		public override int GetFreeMusicId()
		{
			for (int i = 0; i < this.mSongs.Length; i++)
			{
				if (this.mSongs[i] == null)
				{
					return i;
				}
			}
			return -1;
		}

		private SoundEffectInstance ActiveInstance
		{
			get
			{
				if (this.mPlayback != null)
				{
					return this.mPlayback.Instance;
				}
				return this.mWavInstance;
			}
		}

		private void StopCurrent()
		{
			StreamPlayback playback = this.mPlayback;
			this.mPlayback = null;
			if (playback != null)
			{
				DynamicSoundEffectInstance instance = playback.Instance;
				if (instance != null)
				{
					try { instance.Stop(); } catch { }
					try { instance.Dispose(); } catch { }
				}
				VorbisReader reader = playback.Reader;
				playback.Reader = null;
				if (reader != null)
				{
					try { reader.Dispose(); } catch { }
				}
			}
			SoundEffectInstance wavInstance = this.mWavInstance;
			this.mWavInstance = null;
			if (wavInstance != null)
			{
				try { wavInstance.Stop(); } catch { }
				try { wavInstance.Dispose(); } catch { }
			}
			SoundEffect wavEffect = this.mWavEffect;
			this.mWavEffect = null;
			if (wavEffect != null)
			{
				try { wavEffect.Dispose(); } catch { }
			}
		}

		private void ApplyVolume()
		{
			SoundEffectInstance instance = this.ActiveInstance;
			if (instance == null)
			{
				return;
			}
			try
			{
				instance.Volume = this.mEnabled ? this.mVolume : 0f;
			}
			catch { }
		}

		private static StreamPlayback CreateOggPlayback(SongEntry theEntry, bool theLoop)
		{
			VorbisReader reader = new VorbisReader(theEntry.OggPath);
			try
			{
				int channels = reader.Channels;
				int sampleRate = reader.SampleRate;
				if ((channels != 1 && channels != 2) || sampleRate <= 0)
				{
					reader.Dispose();
					return null;
				}
				DynamicSoundEffectInstance instance = new DynamicSoundEffectInstance(
					sampleRate, channels == 1 ? AudioChannels.Mono : AudioChannels.Stereo);
				StreamPlayback playback = new StreamPlayback
				{
					Name = theEntry.Name,
					OggPath = theEntry.OggPath,
					Reader = reader,
					Instance = instance,
					Loop = theLoop,
					Channels = channels,
					SampleRate = sampleRate,
					FramesPerChunk = ChunkFrames,
					FloatBuffer = new float[ChunkFrames * channels]
				};
				if (!SubmitNextChunk(playback))
				{
					try { instance.Dispose(); } catch { }
					reader.Dispose();
					return null;
				}
				return playback;
			}
			catch
			{
				try { reader.Dispose(); } catch { }
				throw;
			}
		}

		private static bool SubmitNextChunk(StreamPlayback thePlayback)
		{
			if (thePlayback.Ended)
			{
				return false;
			}
			int channels = thePlayback.Channels;
			int wantFloats = thePlayback.FramesPerChunk * channels;
			float[] floats = thePlayback.FloatBuffer;
			int total = 0;
			int wrapGuard = 0;
			while (total < wantFloats)
			{
				int read = thePlayback.Reader.ReadSamples(floats, total, wantFloats - total);
				if (read > 0)
				{
					total += read;
					continue;
				}
				if (!thePlayback.Loop)
				{
					thePlayback.Ended = true;
					break;
				}
				wrapGuard++;
				if (wrapGuard > 8)
				{
					thePlayback.Ended = true;
					break;
				}
				VorbisReader oldReader = thePlayback.Reader;
				thePlayback.Reader = new VorbisReader(thePlayback.OggPath);
				try { oldReader.Dispose(); } catch { }
				if (!thePlayback.Wrapped)
				{
					thePlayback.Wrapped = true;
					LogMusic("loop " + thePlayback.Name);
				}
			}
			int usableFloats = (total / channels) * channels;
			if (usableFloats <= 0)
			{
				return false;
			}
			byte[] chunk = new byte[usableFloats * 2];
			for (int i = 0; i < usableFloats; i++)
			{
				float v = floats[i];
				if (float.IsNaN(v)) v = 0f;
				else if (v > 1f) v = 1f;
				else if (v < -1f) v = -1f;
				int s = (int)(v * 32767f);
				chunk[i * 2] = (byte)(s & 0xFF);
				chunk[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
			}
			thePlayback.Instance.SubmitBuffer(chunk, 0, chunk.Length);
			return true;
		}

		private static void LogMusic(string theMessage)
		{
			try
			{
				File.AppendAllText(
					Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pvz_music.log"),
					theMessage + Environment.NewLine);
			}
			catch { }
		}
	}
}
