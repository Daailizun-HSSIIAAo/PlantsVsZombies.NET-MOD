using System;

namespace PvZ.Modding.AddAll
{
	/// <summary>类型化内容句柄：植物 SeedType（自定义 >=100）。只读值；使用 .Value 显式取整数。</summary>
	public struct PlantHandle : IEquatable<PlantHandle>
	{
		public readonly int Value;
		public readonly string Id;
		public PlantHandle(int theValue, string theId = null) { this.Value = theValue; this.Id = theId ?? string.Empty; }
		public static PlantHandle None { get { return new PlantHandle(-1, string.Empty); } }
		public bool IsValid { get { return this.Value >= 0; } }
		public int SeedType { get { return this.Value; } }
		public static explicit operator int(PlantHandle h) { return h.Value; }
		public bool Equals(PlantHandle o) { return this.Value == o.Value; }
		public override bool Equals(object o) { return o is PlantHandle && this.Equals((PlantHandle)o); }
		public override int GetHashCode() { return this.Value; }
		public static bool operator ==(PlantHandle a, PlantHandle b) { return a.Value == b.Value; }
		public static bool operator !=(PlantHandle a, PlantHandle b) { return a.Value != b.Value; }
		public override string ToString() { return this.IsValid ? this.Id + "#" + this.Value : "<none>"; }
	}

	/// <summary>类型化内容句柄：自定义子弹 ProjectileType（>=200）。</summary>
	public struct ProjectileHandle : IEquatable<ProjectileHandle>
	{
		public readonly int Value;
		public readonly string Id;
		public ProjectileHandle(int theValue, string theId = null) { this.Value = theValue; this.Id = theId ?? string.Empty; }
		public static ProjectileHandle None { get { return new ProjectileHandle(-1, string.Empty); } }
		public bool IsValid { get { return this.Value >= 0; } }
		public int ProjectileType { get { return this.Value; } }
		public static explicit operator int(ProjectileHandle h) { return h.Value; }
		public bool Equals(ProjectileHandle o) { return this.Value == o.Value; }
		public override bool Equals(object o) { return o is ProjectileHandle && this.Equals((ProjectileHandle)o); }
		public override int GetHashCode() { return this.Value; }
		public static bool operator ==(ProjectileHandle a, ProjectileHandle b) { return a.Value == b.Value; }
		public static bool operator !=(ProjectileHandle a, ProjectileHandle b) { return a.Value != b.Value; }
		public override string ToString() { return this.IsValid ? this.Id + "#" + this.Value : "<none>"; }
	}

	/// <summary>类型化内容句柄：僵尸原型/精英 ArchetypeId（>=1）。</summary>
	public struct ZombieHandle : IEquatable<ZombieHandle>
	{
		public readonly int Value;
		public readonly string Id;
		public ZombieHandle(int theValue, string theId = null) { this.Value = theValue; this.Id = theId ?? string.Empty; }
		public static ZombieHandle None { get { return new ZombieHandle(-1, string.Empty); } }
		public bool IsValid { get { return this.Value > 0; } }
		public int ArchetypeId { get { return this.Value; } }
		public static explicit operator int(ZombieHandle h) { return h.Value; }
		public bool Equals(ZombieHandle o) { return this.Value == o.Value; }
		public override bool Equals(object o) { return o is ZombieHandle && this.Equals((ZombieHandle)o); }
		public override int GetHashCode() { return this.Value; }
		public static bool operator ==(ZombieHandle a, ZombieHandle b) { return a.Value == b.Value; }
		public static bool operator !=(ZombieHandle a, ZombieHandle b) { return a.Value != b.Value; }
		public override string ToString() { return this.IsValid ? this.Id + "#" + this.Value : "<none>"; }
	}

	/// <summary>已注册内容摘要（查询门面用，不暴露内部定义可变对象）。</summary>
	public sealed class ContentInfo
	{
		public string Kind;
		public string Id;
		public string Name;
		public int NumericId;
		public string OwnerId;
		public bool IsActive;
		public override string ToString() { return this.Kind + " " + this.Id + "#" + this.NumericId + " (" + this.Name + ") owner=" + this.OwnerId + (this.IsActive ? "" : " [disabled]"); }
	}
}
