using System;

namespace Lawn.Modding
{
	/// <summary>
	/// 旧版程序集级预补丁标记：曾用于表示 LAWN.dll 已被 tools\ModPrepatch 在构建期
	/// 注入补丁型 MOD 的 Harmony 补丁 IL（Android 路径）。
	/// 当前工具改用标准 AssemblyMetadataAttribute（PvZPrepatchMarker）做幂等标记，避免 Android 链接器裁剪自定义属性的构造函数；
	/// 仍会识别此旧标记以兼容既有构建产物。本类型无运行时语义。
	/// </summary>
	[AttributeUsage(AttributeTargets.Assembly)]
	internal sealed class PrepatchMarkerAttribute : Attribute
	{
	}
}