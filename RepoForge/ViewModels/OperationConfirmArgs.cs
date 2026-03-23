namespace RepoForge.ViewModels;

/// <summary>A single row shown in the operation confirmation dialog.</summary>
public sealed record OperationConfirmRow(string Column1, string Column2, string Column3 = "");

/// <summary>All data needed to populate the operation confirmation dialog.</summary>
public sealed record OperationConfirmArgs(
    string Title,
    string Description,
    string Col1Header,
    string Col2Header,
    IReadOnlyList<OperationConfirmRow> Rows,
    string Col3Header = "");

