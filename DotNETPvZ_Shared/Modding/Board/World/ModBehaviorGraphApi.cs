// ============================================================================
// 行为图共享服务契约（宿主级 API）。
//
// 目的：让非 Magic 内容包也能通过宿主服务契约复用同一套 EffectGraph 运行时，而不必
// 直接引用 MagicLib；提供方（当前为 magic_edition）在加载时注册 IModBehaviorGraphService。
// 这属于“逐步共享运行时”的契约/消费层：实现仍由 MagicLib 提供，后续可在契约稳定后
// 把通用图引擎下沉到宿主公共程序集。
//
// 约定：
// * graphJson 使用提供方的行为图 JSON 格式（当前与 MagicLib EffectGraph 兼容）；
// * 服务不存在时 API 返回 false 并给出明确错误，不抛出；
// * TryRun 只在当次调用内执行图，不建立持久绑定；需要持续/绑定行为时由内容包自行在
//   其外层的 ModPlantBehaviour / ModZombieBehaviour / 事件回调中重复调用或使用 Magic 专用 API。
// ============================================================================
using System;
using System.Collections.Generic;

namespace Lawn.Modding
{
	public enum ModBehaviorGraphEntityKind
	{
		Board = 0,
		Plant = 1,
		Zombie = 2,
		Projectile = 3
	}

	/// <summary>行为图运行时服务契约。提供方负责 JSON 校验、目标解析、变量注入与执行。</summary>
	public interface IModBehaviorGraphService
	{
		/// <summary>校验图 JSON，返回结构化错误（无错误时 errors 为空数组）。</summary>
		bool Validate(string theGraphJson, out string[] theErrors);
		/// <summary>
		/// 在指定棋盘上执行一次图。theEntityKind=Board 时 theEntity 可为 null；其它类型会作为
		/// 默认 target 绑定。theVariables 会进入图变量表。异常/校验失败通过 theError 返回 false。
		/// </summary>
		bool TryRun(object theBoard, object theEntity, ModBehaviorGraphEntityKind theEntityKind, string theGraphJson,
			IReadOnlyDictionary<string, float> theVariables, out string theError);
	}

	/// <summary>宿主侧行为图服务门面：跨 MOD 可选查询与调用，不直接引用提供方 DLL。</summary>
	public static class ModBehaviorGraphApi
	{
		public const string ServiceId = "pvz.behavior_graph";
		public const int ServiceVersion = 1;
		private const string NotInstalledMessage = "behavior graph service is not installed (provider magic_edition required)";

		public static bool TryGetService(out IModBehaviorGraphService theService)
		{
			IModBehaviorGraphService svc;
			if (ModServiceRegistry.TryGetService<IModBehaviorGraphService>(ServiceId, ServiceVersion, out svc) && svc != null)
			{
				theService = svc;
				return true;
			}
			theService = null;
			return false;
		}

		public static bool IsAvailable { get { IModBehaviorGraphService svc; return TryGetService(out svc); } }

		public static bool Validate(string theGraphJson, out string[] theErrors)
		{
			IModBehaviorGraphService svc;
			if (!TryGetService(out svc))
			{
				theErrors = new[] { NotInstalledMessage };
				return false;
			}
			try { return svc.Validate(theGraphJson, out theErrors); }
			catch (Exception ex) { theErrors = new[] { "behavior graph validate failed: " + ex.Message }; return false; }
		}

		public static bool TryRun(object theBoard, object theEntity, ModBehaviorGraphEntityKind theEntityKind, string theGraphJson,
			IReadOnlyDictionary<string, float> theVariables, out string theError)
		{
			theError = null;
			if (theBoard == null) { theError = "board is null"; return false; }
			IModBehaviorGraphService svc;
			if (!TryGetService(out svc)) { theError = NotInstalledMessage; return false; }
			try
			{
				bool ok = svc.TryRun(theBoard, theEntity, theEntityKind, theGraphJson, theVariables, out theError);
				if (!ok && string.IsNullOrEmpty(theError)) theError = "behavior graph provider rejected the request";
				return ok;
			}
			catch (Exception ex) { theError = "behavior graph run failed: " + ex.Message; return false; }
		}

		public static bool TryRunBoard(object theBoard, string theGraphJson, IReadOnlyDictionary<string, float> theVariables, out string theError)
		{
			return TryRun(theBoard, null, ModBehaviorGraphEntityKind.Board, theGraphJson, theVariables, out theError);
		}

		public static bool TryRunCurrentBoard(string theGraphJson, IReadOnlyDictionary<string, float> theVariables, out string theError)
		{
			object board = null;
			try { board = ModSceneQuery.CurrentBoard(); } catch { }
			return TryRun(board, null, ModBehaviorGraphEntityKind.Board, theGraphJson, theVariables, out theError);
		}
	}
}
