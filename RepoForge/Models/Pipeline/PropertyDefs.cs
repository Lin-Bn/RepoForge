namespace RepoForge.Models.Pipeline;

/// <summary>UI 控件类型，决定 Properties 面板用什么编辑器渲染。</summary>
public enum PropertyValueType
{
    TextBox,
    MultiLineText,
    Number,
    CheckBox,
    ComboBox,
    FilePicker,
    DirectoryPicker,
    KeyValuePairs,

    /// <summary>有限选项的**多选**（由 <see cref="ParameterDef.Options"/> 提供候选），如常用开关列表。</summary>
    CheckBoxList
}

/// <summary>下拉选项。</summary>
public sealed class SelectOption
{
    public string Value { get; init; } = string.Empty;
    public string Display { get; init; } = string.Empty;
}

/// <summary>单个参数的定义，描述如何渲染编辑控件。</summary>
public sealed class ParameterDef
{
    public string Key { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string? Description { get; init; }
    public PropertyValueType ValueType { get; init; }
    public object? DefaultValue { get; init; }
    public bool IsRequired { get; init; }
    public int Order { get; init; }

    // TextBox
    public string? Placeholder { get; init; }
    public int? MaxLength { get; init; }

    // Number
    public double? MinValue { get; init; }
    public double? MaxValue { get; init; }
    public double? Step { get; init; }

    // ComboBox
    public IReadOnlyList<SelectOption>? Options { get; init; }

    // FilePicker / DirectoryPicker
    public string? FileFilter { get; init; }

    // KeyValuePairs
    public string? KeyFieldName { get; init; }
    public string? ValueFieldName { get; init; }
}

/// <summary>参数分组（在 Properties 面板渲染一个 Expander）。</summary>
public sealed class ParameterGroup
{
    public string GroupName { get; init; } = string.Empty;
    public bool IsExpanded { get; init; } = true;
    public IReadOnlyList<ParameterDef> Parameters { get; init; } = [];
}

/// <summary>配置校验结果。</summary>
public sealed class ValidationResult
{
    public bool IsValid { get; init; } = true;
    public List<string> Errors { get; init; } = [];

    public static ValidationResult Ok() => new() { IsValid = true };
    public static ValidationResult Fail(string error) => new() { IsValid = false, Errors = [error] };
    public static ValidationResult FailMany(List<string> errors) => new() { IsValid = false, Errors = errors };
}
