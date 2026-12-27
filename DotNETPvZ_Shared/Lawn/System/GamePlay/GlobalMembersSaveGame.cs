using System;
using Sexy;
using Sexy.TodLib;

namespace Lawn
{
	
	internal static class GlobalMembersSaveGame
	{
		
		public static bool LawnLoadGame(Board mBoard, string theFilePath)
		{
			try
			{
				Sexy.Buffer b = new Sexy.Buffer();
				if (!GlobalStaticVars.gSexyAppBase.ReadBufferFromFile(theFilePath, ref b, false))
				{
					Lawn.Modding.ModSavePersistence.Log("读档失败，未能读取文件: " + theFilePath);
					return false;
				}
				return mBoard.LoadFromFile(b);
			}
			catch (Exception ex)
			{
				string message = ex.Message;
				// 存档读取失败必须留下可见日志：此前异常只被吞掉并返回 false，玩家看到的是存档直接丢失。
				Lawn.Modding.ModSavePersistence.Log("读档失败(" + theFilePath + "): " + ex);
				EffectSystem.gEffectSystem?.EffectSystemFreeAll();
				return false;
			}
		}

		
		public static bool LawnSaveGame(Board mBoard, string theFilePath)
		{
			// 序列化成功前不接触上一次存档。
			try
			{
				var buffer = new Sexy.Buffer();
				return mBoard.SaveToFile(buffer) && mBoard.mApp.WriteBufferToFile(theFilePath, buffer);
			}
			catch (Exception ex)
			{
				Lawn.Modding.ModSavePersistence.Log("存档失败: " + ex.Message);
				return false;
			}
		}

		
		public static void SyncParticleEmitter(TodParticleSystem theParticleSystem, ref TodParticleEmitter theParticleEmitter, ref GlobalMembersSaveGame.SaveGameContext theContext)
		{
		}

		
		public static void SyncParticleSystem(Board theBoard, TodParticleSystem theParticleSystem, ref GlobalMembersSaveGame.SaveGameContext theContext)
		{
		}

		
		public static void SyncReanimation(Board theBoard, Reanimation theReanimation, ref GlobalMembersSaveGame.SaveGameContext theContext)
		{
		}

		
		public static void SyncBoard(ref GlobalMembersSaveGame.SaveGameContext theContext, Board mBoard)
		{
		}

		
		public static void FixBoardAfterLoad(Board mBoard)
		{
		}

		
		public const uint SAVE_FILE_VERSION = 2U;

		
		internal struct SaveFileHeader
		{
			
			public uint mMagicNumber;

			
			public uint mBuildVersion;

			
			public uint mBuildDate;
		}

		
		internal class SaveGameContext
		{
			
			public void SyncInt(ref int theInt)
			{
			}

			
			public void SyncUint(ref uint theUint)
			{
			}

			
			public void SyncReanimationDef(ref ReanimatorDefinition theDefinition)
			{
			}

			
			public void SyncParticleDef(ref TodParticleDefinition theDefinition)
			{
			}

			
			public void SyncTrailDef(ref TrailDefinition theDefinition)
			{
			}

			
			public void SyncImage(ref Image theImage)
			{
			}

			
			public Sexy.Buffer mBuffer = new Sexy.Buffer();

			
			public bool mFailed;

			
			public bool mReading;
		}
	}
}
