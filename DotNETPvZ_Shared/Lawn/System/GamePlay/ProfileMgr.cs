using System;
using System.Collections.Generic;
using Sexy;
using Buffer = Sexy.Buffer;

namespace Lawn
{
	
	internal class ProfileMgr
	{
		
		protected void DeleteOldestProfile()
		{
			if (this.mProfileMap.Count == 0)
			{
				return;
			}
			Dictionary<string, PlayerInfo>.Enumerator enumerator = this.mProfileMap.GetEnumerator();
			Dictionary<string, PlayerInfo>.Enumerator enumerator2 = enumerator;
			while (enumerator.MoveNext())
			{
				KeyValuePair<string, PlayerInfo> keyValuePair = enumerator.Current;
				uint mUseSeq = keyValuePair.Value.mUseSeq;
				KeyValuePair<string, PlayerInfo> keyValuePair2 = enumerator2.Current;
				if (mUseSeq < keyValuePair2.Value.mUseSeq)
				{
					enumerator2 = enumerator;
				}
			}
			KeyValuePair<string, PlayerInfo> keyValuePair3 = enumerator2.Current;
			keyValuePair3.Value.DeleteUserFiles();
			Dictionary<string, PlayerInfo> dictionary = this.mProfileMap;
			KeyValuePair<string, PlayerInfo> keyValuePair4 = enumerator2.Current;
			dictionary.Remove(keyValuePair4.Key);
			Lawn.Modding.ModProfileEvents.RaiseProfileRemoved(keyValuePair4.Value, true, this.mProfileMap.Count);
		}

		
		protected void DeleteOldProfiles()
		{
			while (this.mProfileMap.Count > 200)
			{
				this.DeleteOldestProfile();
			}
		}

		
		public ProfileMgr()
		{
			this.Clear();
		}

		
		public void Dispose()
		{
		}

		
		public void Clear()
		{
			this.mProfileMap.Clear();
			ProfileMgr.mNextProfileId = 1U;
			this.mNextProfileUseSeq = 1U;
			this.mLastMoreGamesUpdate = DateTime.Now;
		}

		
		private static string GetSaveFile()
		{
			return GlobalStaticVars.GetDocumentsDir() + "userdata/users.dat";
		}

		
		public void Load()
		{
			bool success = true;
			try
			{
				string saveFile = ProfileMgr.GetSaveFile();
				Buffer buffer = new Buffer();
				if (GlobalStaticVars.gSexyAppBase.ReadBufferFromFile(saveFile, ref buffer, false))
				{
					int num = buffer.ReadLong();
					int num2 = buffer.ReadLong();
					for (int i = 0; i < num2; i++)
					{
						uint num3 = (uint)buffer.ReadLong();
						if (ProfileMgr.mNextProfileId <= num3)
						{
							ProfileMgr.mNextProfileId = num3 + 1U;
						}
						PlayerInfo playerInfo = new PlayerInfo(num3);
						if (playerInfo.LoadDetails())
						{
							this.mProfileMap.Add(playerInfo.mName, playerInfo);
						}
					}
					this.activeUser = buffer.ReadString();
					if (buffer.ReadLong() != 555)
					{
						throw new Exception("Profile Manager: Save check number mismatch");
					}
				}
			}
			catch (Exception ex)
			{
				string message = ex.Message;
				success = false;
				this.mProfileMap.Clear();
			}
			Lawn.Modding.ModProfileEvents.RaiseProfileManagerLoaded(success, this.mProfileMap.Count);
		}

		
		public void Save()
		{
			bool success = false;
			try
			{
				string saveFile = ProfileMgr.GetSaveFile();
				Buffer buffer = new Buffer();
				buffer.WriteLong(1);
				buffer.WriteLong(this.mProfileMap.Count);
				foreach (PlayerInfo playerInfo in this.mProfileMap.Values)
				{
					buffer.WriteLong((int)playerInfo.mId);
					playerInfo.SaveDetails();
				}
				buffer.WriteString((GlobalStaticVars.gLawnApp.mPlayerInfo != null) ? GlobalStaticVars.gLawnApp.mPlayerInfo.mName : string.Empty);
				buffer.WriteLong(555);
				success = GlobalStaticVars.gSexyAppBase.WriteBufferToFile(saveFile, buffer);
			}
			catch (Exception ex)
			{
				string message = ex.Message;
			}
			Lawn.Modding.ModProfileEvents.RaiseProfileManagerSaved(success, this.mProfileMap.Count);
		}

		
		public int GetNumProfiles()
		{
			return this.mProfileMap.Count;
		}

		
		public PlayerInfo GetProfile(string theName)
		{
			if (this.mProfileMap.ContainsKey(theName))
			{
				PlayerInfo playerInfo = this.mProfileMap[theName];
				playerInfo.LoadDetails();
				playerInfo.mUseSeq = this.mNextProfileUseSeq++;
				return playerInfo;
			}
			return null;
		}

		
		public PlayerInfo AddProfile(string theName)
		{
			if (string.IsNullOrEmpty(theName) || this.mProfileMap.ContainsKey(theName)) return null;
			this.mProfileMap.Add(theName, new PlayerInfo());
			PlayerInfo playerInfo = this.mProfileMap[theName];
			playerInfo.mName = theName;
			playerInfo.mId = ProfileMgr.GetNewProfileId();
			playerInfo.mUseSeq = this.mNextProfileUseSeq++;
			this.DeleteOldProfiles();
			Lawn.Modding.ModProfileEvents.RaiseProfileCreated(playerInfo, this.mProfileMap.Count);
			return playerInfo;
		}

		
		public static uint GetNewProfileId()
		{
			return ProfileMgr.mNextProfileId++;
		}

		
		public PlayerInfo GetAnyProfile()
		{
			if (this.mProfileMap.Count == 0)
			{
				return null;
			}
			if (!string.IsNullOrEmpty(this.activeUser))
			{
				foreach (PlayerInfo playerInfo in this.mProfileMap.Values)
				{
					if (playerInfo.mName == this.activeUser)
					{
						return playerInfo;
					}
				}
			}
			Dictionary<string, PlayerInfo>.Enumerator enumerator2 = this.mProfileMap.GetEnumerator();
			enumerator2.MoveNext();
			KeyValuePair<string, PlayerInfo> keyValuePair = enumerator2.Current;
			PlayerInfo value = keyValuePair.Value;
			value.LoadDetails();
			value.mUseSeq = this.mNextProfileUseSeq++;
			return value;
		}

		
		public bool DeleteProfile(string theName)
		{
			PlayerInfo playerInfo = this.mProfileMap[theName];
			playerInfo.DeleteUserFiles();
			bool removed = this.mProfileMap.Remove(theName);
			Lawn.Modding.ModProfileEvents.RaiseProfileRemoved(playerInfo, removed, this.mProfileMap.Count);
			return removed;
		}

		
		public bool RenameProfile(string theOldName, string theNewName)
		{
			if (string.IsNullOrEmpty(theOldName) || string.IsNullOrEmpty(theNewName) ||
				!this.mProfileMap.TryGetValue(theOldName, out PlayerInfo playerInfo)) return false;
			if (theOldName == theNewName)
			{
				return true;
			}
			// Keep the same case-sensitive semantics as the player index stored in users.dat.
			if (this.mProfileMap.ContainsKey(theNewName)) return false;
			this.mProfileMap.Add(theNewName, playerInfo);
			this.mProfileMap.Remove(theOldName);
			playerInfo.mName = theNewName;
			if (this.activeUser == theOldName) this.activeUser = theNewName;
			Lawn.Modding.ModProfileEvents.RaiseProfileRenamed(playerInfo, theOldName, theNewName, this.mProfileMap.Count);
			return true;
		}

		
		public Dictionary<string, PlayerInfo> GetProfileMap()
		{
			return this.mProfileMap;
		}

		
		private const int saveFileVersion = 1;

		
		private const int saveCheckNumber = 555;

		
		private Dictionary<string, PlayerInfo> mProfileMap = new Dictionary<string, PlayerInfo>();

		
		private static uint mNextProfileId;

		
		private uint mNextProfileUseSeq;

		
		public DateTime mLastMoreGamesUpdate = default(DateTime);

		
		private string activeUser;
	}
}
