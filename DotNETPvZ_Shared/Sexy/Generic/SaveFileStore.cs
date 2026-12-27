using System;
using System.IO;
using System.IO.IsolatedStorage;

namespace Sexy
{
	// IsolatedStorage has no replace operation. A same-directory backup survives
	// process termination between the two moves. All access takes the same lock.
	internal sealed class SaveFileStore
	{
		private static readonly object Gate = new object();
		private readonly Func<string, bool> exists;
		private readonly Action<string> delete;
		private readonly Action<string, string> move;
		private readonly Func<string, FileMode, FileAccess, Stream> open;

		internal SaveFileStore(IsolatedStorageFile store)
			: this(store.FileExists, store.DeleteFile, store.MoveFile,
				(path, mode, access) => store.OpenFile(path, mode, access, FileShare.None)) { }

		// The self-test supplies a private filesystem and never opens the user store.
		internal SaveFileStore(Func<string, bool> exists, Action<string> delete,
			Action<string, string> move, Func<string, FileMode, FileAccess, Stream> open)
		{
			this.exists = exists;
			this.delete = delete;
			this.move = move;
			this.open = open;
		}

		private void Recover(string path)
		{
			if (!exists(path) && exists(path + ".previous")) move(path + ".previous", path);
		}

		private void Cleanup(string path)
		{
			try { if (exists(path)) delete(path); }
			catch (Exception ex) when (ex is IOException || ex is IsolatedStorageException || ex is UnauthorizedAccessException) { }
		}

		internal bool Exists(string path)
		{
			lock (Gate)
			{
				Recover(path);
				return exists(path);
			}
		}

		internal void Delete(string path)
		{
			lock (Gate)
			{
				if (exists(path + ".previous")) delete(path + ".previous");
				if (exists(path)) delete(path);
			}
		}

		internal bool Archive(string path)
		{
			lock (Gate)
			{
				if (!Exists(path)) return false;
				// Keep any remaining backup separate from the recovery slot.
				string suffix = ".recovery-" + Guid.NewGuid().ToString("N");
				if (exists(path + ".previous")) move(path + ".previous", path + suffix + ".previous");
				move(path, path + suffix);
				return true;
			}
		}

		internal bool Read(string path, Buffer destination)
		{
			lock (Gate)
			{
				if (!Exists(path)) return false;
				using (Stream input = open(path, FileMode.Open, FileAccess.Read))
				{
					byte[] data = new byte[checked((int)input.Length)];
					int offset = 0;
					while (offset < data.Length)
					{
						int n = input.Read(data, offset, data.Length - offset);
						if (n == 0) throw new EndOfStreamException();
						offset += n;
					}
					destination.Data = data;
					return true;
				}
			}
		}

		internal void Write(string path, Buffer buffer)
		{
			lock (Gate)
			{
				Recover(path);
				string temp = path + ".writing";
				string previous = path + ".previous";
				try
				{
					using (Stream output = open(temp, FileMode.Create, FileAccess.Write))
					{
						buffer.mData.WriteTo(output); // Logical Length only, never GetBuffer().Length.
						output.Flush();
						if (output.Length != buffer.mData.Length) throw new IOException("存档长度不符");
					}
					if (exists(previous)) delete(previous);
					if (exists(path)) move(path, previous);
					try { move(temp, path); }
					catch
					{
						Recover(path);
						throw;
					}
					// Failure to remove the backup after commit must not undo the new save.
					Cleanup(previous);
				}
				finally
				{
					Cleanup(temp);
				}
			}
		}
	}
}
