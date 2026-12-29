using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EngineNS.Editor;
using EngineNS.EGui.UIProxy;
using NUnit.Framework;

namespace EngineNS.Tests.Editor;

[TestFixture, NonParallelizable]
public class EditorMenuTests
{
    private enum Mode { Fast, Full }
    private static int sCalls;
    private static (int, string, bool, Mode) sLast;
    private List<MenuItemProxy> mMenus;
    private TtEditorMenuRegistry mRegistry;
    private readonly Assembly[] mSources = { typeof(EditorMenuTests).Assembly };

    [TtEditorMenu("Tools/Examples/Direct")]
    private static void Direct() => ++sCalls;

    [TtEditorMenu("Tools/Examples/With arguments")]
    private static void Run(int count, string label = "initial", bool visible = true, Mode mode = Mode.Fast)
    {
        ++sCalls;
        sLast = (count, label, visible, mode);
    }

    [TtEditorMenu("Tools/Examples/Invalid")]
    private static void Invalid(ref int count) => ++count;

    [TtEditorMenu("Tools/Existing")]
    private static void Conflict() => ++sCalls;

    [SetUp]
    public void Setup()
    {
        sCalls = 0;
        mMenus = new List<MenuItemProxy>
        {
            new() { MenuName = "Tools", IsTopMenuItem = true, SubMenus = { new MenuItemProxy { MenuName = "Existing" } } }
        };
        mRegistry = new TtEditorMenuRegistry(mMenus);
        mRegistry.Sync(mSources);
    }

    private void Click(string name)
    {
        var menu = MenuItemProxy.FindSubMenu(mMenus.Single(), new[] { "Examples", name });
        Assert.That(menu, Is.Not.Null);
        menu.Action(menu, default);
    }

    [Test]
    public void CreatesTopLevelMenuAndRemovesItOnUnload()
    {
        var menus = new List<MenuItemProxy>();
        var registry = new TtEditorMenuRegistry(menus);
        registry.Sync(mSources);
        var root = menus.Single();
        Assert.That(root.IsTopMenuItem, Is.True);
        var command = MenuItemProxy.FindSubMenu(root, new[] { "Examples", "Direct" });
        command.Action(command, default);
        Assert.That(sCalls, Is.EqualTo(1));
        registry.Sync(Array.Empty<Assembly>());
        Assert.That(menus, Is.Empty);
    }

    [Test]
    public void DirectCommandMergesOnceAndKeepsExistingMenus()
    {
        mRegistry.Sync(mSources);
        Click("Direct");
        Assert.That(sCalls, Is.EqualTo(1));
        Assert.That(mRegistry.Pending, Is.Null);
        Assert.That(mMenus.Single().SubMenus.Count, Is.EqualTo(2));
        Assert.That(((MenuItemProxy)mMenus[0].SubMenus[0]).Action, Is.Null);
        Assert.That(MenuItemProxy.FindSubMenu(mMenus[0], new[] { "Examples", "Invalid" }), Is.Null);
    }

    [Test]
    public void ParameterDefaultsCanBeEditedAndConfirmedOnlyOnce()
    {
        Click("With arguments");
        var args = mRegistry.Pending;
        Assert.That(sCalls, Is.Zero);
        Assert.That(args.GetPropertyValue("count"), Is.EqualTo(0));
        Assert.That(args.GetPropertyValue("label"), Is.EqualTo("initial"));
        Assert.That(args.GetPropertyValue("visible"), Is.True);
        Assert.That(args.GetPropertyValue("mode"), Is.EqualTo(Mode.Fast));
        args.SetPropertyValue("mode", Mode.Full);
        args.SetPropertyValue("visible", false);
        args.SetPropertyValue("count", 7);
        args.SetPropertyValue("label", "custom");
        mRegistry.Confirm();
        mRegistry.Confirm();
        Assert.That(sCalls, Is.EqualTo(1));
        Assert.That(sLast, Is.EqualTo((7, "custom", false, Mode.Full)));
        Assert.That(mRegistry.Pending, Is.Null);
    }

    [Test]
    public void CancelAndUnloadDiscardEditsAndRemoveOnlyOwnedMenus()
    {
        Click("With arguments");
        mRegistry.Pending.SetPropertyValue("label", "discard");
        mRegistry.Cancel();
        mRegistry.Confirm();
        Click("With arguments");
        Assert.That(mRegistry.Pending.GetPropertyValue("label"), Is.EqualTo("initial"));
        mRegistry.Sync(Array.Empty<Assembly>());
        mRegistry.Confirm();
        Assert.That(sCalls, Is.Zero);
        Assert.That(mMenus.Single().SubMenus.Count, Is.EqualTo(1));
        mRegistry.Sync(mSources);
        Click("Direct");
        Assert.That(sCalls, Is.EqualTo(1));
    }
}
