using System.Globalization;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

[TestClass]
public class RunHistoryDisplayTests
{
    [TestMethod]
    public void OperationConverter_TranslatesLegacyAndNewValues()
    {
        var converter = new RunHistoryOperationConverter();
        object Convert(string value) => converter.Convert(value, typeof(string), new object(), CultureInfo.InvariantCulture);

        Assert.AreEqual("构建", Convert("Build"));
        Assert.AreEqual("仅脚本", Convert("Script Run"));
        Assert.AreEqual("Git 拉取", Convert("Git Pull"));
        Assert.AreEqual("Git 获取", Convert("Git Fetch"));
        Assert.AreEqual("模板：Release", Convert("Template: Release"));
        Assert.AreEqual("模板：Release", Convert("模板：Release"));
        Assert.AreEqual("自定义操作", Convert("自定义操作"));
    }

    [TestMethod]
    public void StatusConverter_TranslatesLegacyStatuses()
    {
        var converter = new RunHistoryStatusConverter();
        object Convert(string value) => converter.Convert(value, typeof(string), new object(), CultureInfo.InvariantCulture);

        Assert.AreEqual("成功", Convert("Success"));
        Assert.AreEqual("部分成功", Convert("Partial"));
        Assert.AreEqual("失败", Convert("Failed"));
        Assert.AreEqual("已取消", Convert("Cancelled"));
        Assert.AreEqual("未知", Convert("未知"));
    }
}
