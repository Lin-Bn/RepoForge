using RepoForge.Models.Pipeline;
using RepoForge.Plugins.Build;
using RepoForge.Services;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 数据驱动属性面板：<see cref="ParameterGroupViewModel"/> 与
/// <see cref="ParameterItemViewModel"/>（反射桥接 Key ↔ 配置属性）。
/// </summary>
[TestClass]
public class ParameterPanelTests
{
    private static MSBuildNodeType Type() => new(new BuildService());

    /// <summary>为指定参数 Key 构造一个面板项（配置为该类型的默认配置）。</summary>
    private static ParameterItemViewModel Item(string key)
    {
        var type = Type();
        var config = type.CreateDefaultConfig();
        var def = type.ParameterGroups
            .SelectMany(g => g.Parameters)
            .Single(p => p.Key == key);
        return new ParameterItemViewModel(def, config);
    }

    // ── 分组 ────────────────────────────────────────────────────────────────

    [TestMethod]
    public void GroupViewModel_OrdersParametersByOrder()
    {
        var type = Type();
        var config = type.CreateDefaultConfig();
        var group = type.ParameterGroups[1];   // Build Options

        var vm = new ParameterGroupViewModel(group, config);

        var orders = vm.Parameters.Select(p => p.Def.Order).ToList();
        CollectionAssert.AreEqual(orders.OrderBy(o => o).ToList(), orders,
            "参数应按 Order 升序排列。");
        Assert.AreEqual(group.GroupName, vm.GroupName);
    }

    // ── 值读写（反射桥接） ──────────────────────────────────────────────────

    [TestMethod]
    public void Value_StringProperty_RoundTrips()
    {
        var item = Item(nameof(MSBuildNodeConfig.ProjectPath));

        item.Value = @"C:\repo\App.csproj";

        Assert.AreEqual(@"C:\repo\App.csproj", item.Value);
    }

    [TestMethod]
    public void Value_IntProperty_ParsesValidNumber()
    {
        var item = Item(nameof(MSBuildNodeConfig.TimeoutSeconds));

        item.Value = "120";

        Assert.AreEqual("120", item.Value);
    }

    [TestMethod]
    public void Value_IntProperty_InvalidInput_FallsBackToDefault()
    {
        var item = Item(nameof(MSBuildNodeConfig.TimeoutSeconds));

        item.Value = "not-a-number";

        Assert.AreEqual("0", item.Value, "无法解析时应回退到 ParameterDef.DefaultValue（0 = 不超时）。");
    }

    [TestMethod]
    public void Value_MissingProperty_IsSafeNoOp()
    {
        var def = new ParameterDef
        {
            Key = "DoesNotExistOnConfig",
            DisplayName = "Ghost",
            ValueType = PropertyValueType.TextBox
        };
        var item = new ParameterItemViewModel(def, new MSBuildNodeConfig());

        Assert.AreEqual(string.Empty, item.Value);

        item.Value = "whatever";   // 不应抛异常

        Assert.AreEqual(string.Empty, item.Value);
    }

    [TestMethod]
    public void BoolValue_NonBoolProperty_IsSafeNoOp()
    {
        var item = Item(nameof(MSBuildNodeConfig.ProjectPath));

        Assert.IsFalse(item.BoolValue);

        item.BoolValue = true;   // 目标属性不是 bool，应被忽略

        Assert.IsFalse(item.BoolValue);
    }

    // ── 编辑器选择标志 ──────────────────────────────────────────────────────

    [TestMethod]
    public void EditorFlags_MatchValueTypes()
    {
        var projectPath = Item(nameof(MSBuildNodeConfig.ProjectPath));
        Assert.IsTrue(projectPath.IsPicker, "FilePicker 应标记为 IsPicker。");
        Assert.IsTrue(projectPath.IsText);

        var extraArgs = Item(nameof(MSBuildNodeConfig.ExtraArguments));
        Assert.IsTrue(extraArgs.IsMultiLine, "MultiLineText 应标记为 IsMultiLine。");
        Assert.IsFalse(extraArgs.IsText);

        var target = Item(nameof(MSBuildNodeConfig.Target));
        Assert.IsTrue(target.IsOptions, "带 Options 的 ComboBox 应标记为 IsOptions。");
        Assert.IsFalse(target.IsText);

        var timeout = Item(nameof(MSBuildNodeConfig.TimeoutSeconds));
        Assert.IsTrue(timeout.IsText, "Number 应回退到文本框编辑器。");
        Assert.IsFalse(timeout.IsPicker);
    }

    [TestMethod]
    public void RequiredFlag_IsExposedForValidationUi()
    {
        Assert.IsTrue(Item(nameof(MSBuildNodeConfig.ProjectPath)).IsRequired);
        Assert.IsFalse(Item(nameof(MSBuildNodeConfig.Target)).IsRequired);
    }
}
