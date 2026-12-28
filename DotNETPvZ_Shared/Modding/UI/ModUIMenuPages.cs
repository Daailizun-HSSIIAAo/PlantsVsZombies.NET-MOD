using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Lawn.Modding
{
	/// <summary>MOD 自有详情子页：在官方 MOD 详情中显示为条目，点击以注册 owner 身份打开自定义 ModPanel。</summary>
	public sealed class ModMenuPageSpec
	{
		public string Id, Title, Description, IconArtId;
		public bool RequiresCheatMode;
		public Action<ModMenuPage> OnOpen;
		/// <summary>可选可见条件；在 ModDetailDialog 构造时经 ModMenuRegistry.GetPages 求值，异常视为不可见；点击子页条目时不会再次求值。</summary>
		public Func<bool> When;
	}

	public sealed class ModMenuPage
	{
		public string Id, OwnerId, OwnerName;
		public ModMenuPageSpec Spec;
		public object Tag;
	}

	public static partial class ModMenuRegistry
	{
		private static readonly List<ModMenuPage> sPages = new List<ModMenuPage>();

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static ModMenuPage RegisterPage(ModMenuPageSpec theSpec)
		{
			if (theSpec == null) throw new ArgumentNullException("theSpec");
			if (string.IsNullOrWhiteSpace(theSpec.Id)) throw new ArgumentException("Page Id is required.", "theSpec");
			if (theSpec.OnOpen == null) throw new ArgumentException("Page OnOpen callback is required.", "theSpec");
			string owner = null, ownerName = null;
			ModOwner ctx = ModContext.Current;
			if (ctx != null && !string.IsNullOrEmpty(ctx.Id)) { owner = ctx.Id; ownerName = string.IsNullOrEmpty(ctx.Name) ? owner : ctx.Name; }
			else
			{
				Type declaring = theSpec.OnOpen.Method != null ? theSpec.OnOpen.Method.DeclaringType : null;
				if (declaring != null) foreach (ModLoader.LoadedModState st in ModLoader.SnapshotLoadedStates()) if (st != null && st.Assembly == declaring.Assembly && st.Info != null) { owner = st.Info.Id; ownerName = string.IsNullOrEmpty(st.Info.Name) ? owner : st.Info.Name; break; }
			}
			if (string.IsNullOrEmpty(owner)) owner = "unknown";
			ModMenuPage page = new ModMenuPage { Id = theSpec.Id.Trim(), OwnerId = owner, OwnerName = ownerName ?? owner, Spec = theSpec };
			lock (sLock)
			{
				ModMenuPage existing = null;
				for (int i = 0; i < sPages.Count; i++) if (sPages[i] != null && string.Equals(sPages[i].Id, page.Id, StringComparison.OrdinalIgnoreCase)) { existing = sPages[i]; break; }
				if (existing != null && !string.Equals(existing.OwnerId, owner, StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("菜单子页 Id 已被其他 MOD 使用: " + page.Id + " (" + existing.OwnerId + ")");
				if (existing != null) sPages.Remove(existing);
				sPages.Add(page);
			}
			return page;
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		public static bool UnregisterPage(string theId)
		{
			if (string.IsNullOrEmpty(theId)) return false;
			ModOwner ownerObj = ModContext.Current ?? ModContext.ResolveOwner(System.Reflection.Assembly.GetCallingAssembly());
			string owner = ownerObj != null && !string.IsNullOrEmpty(ownerObj.Id) ? ownerObj.Id : "unknown";
			lock (sLock) return sPages.RemoveAll(delegate(ModMenuPage p) { return p != null && string.Equals(p.OwnerId, owner, StringComparison.OrdinalIgnoreCase) && string.Equals(p.Id, theId, StringComparison.OrdinalIgnoreCase); }) > 0;
		}

		public static ModMenuPage[] GetPages(string theOwnerId = null)
		{
			lock (sLock)
			{
				List<ModMenuPage> list = new List<ModMenuPage>();
				foreach (ModMenuPage p in sPages)
				{
					if (p == null || (theOwnerId != null && !string.Equals(p.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase))) continue;
					if (p.Spec.When == null) { list.Add(p); continue; }
					try { bool visible; using (ModContext.Activate(new ModOwner(p.OwnerId, p.OwnerName, null))) visible = p.Spec.When(); if (visible) list.Add(p); } catch (Exception ex) { ModDiagnostics.Log("UI", "menu page When failed: " + ex.Message); }
				}
				return list.ToArray();
			}
		}

		internal static int RemovePagesByOwner(string theOwnerId) { if (string.IsNullOrEmpty(theOwnerId)) return 0; lock (sLock) return sPages.RemoveAll(delegate(ModMenuPage p) { return p != null && string.Equals(p.OwnerId, theOwnerId, StringComparison.OrdinalIgnoreCase); }); }
	}

	public static partial class ModUIApi
	{
		/// <summary>以指定 owner 身份执行回调，使回调内 AddPanel/AddWidget/RegisterTheme 等正确归属该 MOD。</summary>
		public static void RunInOwnerScope(string ownerId, Action callback)
		{
			if (string.IsNullOrEmpty(ownerId)) throw new ArgumentException("ownerId is required.", "ownerId");
			if (callback == null) return;
			using (ModContext.Push(ownerId, ownerId, null)) callback();
		}
	}
}
