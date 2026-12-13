using System.Text.Json;
using System.Text.RegularExpressions;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 模板/settings 的落盘格式兼容性：枚举以字符串保存，旧版本写下的数字仍要能读入并升级。
/// </summary>
[TestClass]
public class SerializationCompatibilityTests
{
    private const string LegacyNumericTemplate = """
        {
          "Nodes": [
            { "Id": "n1", "Kind": 8, "DisplayName": "Save", "X": 0, "Y": 0 }
          ],
          "Edges": []
        }
        """;

    [TestMethod]
    public void NodeKind_WritesNameInsteadOfNumber()
    {
        var model = new PipelineCanvasModel
        {
            Nodes = [new PipelineNodeModel { Kind = PipelineNodeKind.VersionSave }]
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(model));
        var kind = doc.RootElement.GetProperty("Nodes")[0].GetProperty("Kind");

        Assert.AreEqual(JsonValueKind.String, kind.ValueKind, "Kind 必须以字符串落盘，否则枚举插值会整体漂移。");
        StringAssert.Matches(kind.GetString()!, new Regex("^(VersionSave|Version)$"));
    }

    [TestMethod]
    public void LegacyNumericKind_StillDeserializes()
    {
        var model = JsonSerializer.Deserialize<PipelineCanvasModel>(LegacyNumericTemplate);

        Assert.IsNotNull(model);
        Assert.AreEqual(PipelineNodeKind.VersionSave, model.Nodes[0].Kind,
            "旧模板里的数字 Kind（8 = VersionSave）必须仍能读入。");
    }

    [TestMethod]
    public void LegacyNumericTemplate_IsUpgradedToStringOnSave()
    {
        var canvas = new PipelineCanvasViewModel();
        canvas.DeserializeFromJson(LegacyNumericTemplate);

        var saved = canvas.SerializeToJson();

        Assert.IsFalse(saved.Contains("\"Kind\": 8"), "保存后不应再写数字 Kind。");
        StringAssert.Matches(saved, new Regex("\"Kind\": \"(VersionSave|Version)\""));

        var reloaded = new PipelineCanvasViewModel();
        reloaded.DeserializeFromJson(saved);
        Assert.AreEqual(PipelineNodeKind.VersionSave, reloaded.Nodes[0].Kind, "升级后的模板必须能原样读回。");
    }

    [TestMethod]
    public void StageExecutionMode_WritesString_AndReadsLegacyNumber()
    {
        var settings = new AppSettings { BuildExecutionMode = StageExecutionMode.ParallelBounded };
        var json = JsonSerializer.Serialize(settings);
        using (var doc = JsonDocument.Parse(json))
            Assert.AreEqual("ParallelBounded",
                doc.RootElement.GetProperty("BuildExecutionMode").GetString(),
                "设置里的执行模式应以字符串保存。");

        var legacy = JsonSerializer.Deserialize<AppSettings>("""{ "BuildExecutionMode": 1 }""");
        Assert.IsNotNull(legacy);
        Assert.AreEqual(StageExecutionMode.Parallel, legacy.BuildExecutionMode,
            "旧 settings.json 里的数字仍应可读。");
    }

    [TestMethod]
    public void CanvasModel_ExecutionMode_IsStringAndRoundTrips()
    {
        var model = new PipelineCanvasModel
        {
            ExecutionMode = StageExecutionMode.ParallelBounded,
            MaxParallelism = 3,
            ContinueOnFailure = true
        };

        var json = JsonSerializer.Serialize(model);
        using (var doc = JsonDocument.Parse(json))
            Assert.AreEqual("ParallelBounded",
                doc.RootElement.GetProperty("ExecutionMode").GetString(),
                "模板里的执行设置应以字符串保存。");

        var back = JsonSerializer.Deserialize<PipelineCanvasModel>(json);
        Assert.IsNotNull(back);
        Assert.AreEqual(StageExecutionMode.ParallelBounded, back.ExecutionMode);
        Assert.AreEqual(3, back.MaxParallelism);
        Assert.IsTrue(back.ContinueOnFailure);
    }

    [TestMethod]
    public void AppSettings_GitTimeout_RoundTrips_AndOldSettingsDefaultToZero()
    {
        var json = JsonSerializer.Serialize(new AppSettings { GitTimeoutSeconds = 120 });
        using (var doc = JsonDocument.Parse(json))
            Assert.AreEqual(120, doc.RootElement.GetProperty("GitTimeoutSeconds").GetInt32());

        var legacy = JsonSerializer.Deserialize<AppSettings>("""{ "GlobalConfiguration": "Debug" }""");
        Assert.IsNotNull(legacy);
        Assert.AreEqual(0, legacy.GitTimeoutSeconds, "旧 settings 缺该字段时应默认 0（不超时）。");
    }
}
