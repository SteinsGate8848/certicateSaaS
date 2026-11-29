using System.Text.Json.Serialization;
using FSH.Framework.Shared.Persistence;
using Mediator;

namespace FSH.Modules.Certificates.Contracts;

public sealed record FieldMapping(string FieldKey, string ColumnId);
public sealed record RosterFilter(string ColumnId, string Op, string? Value = null);
public sealed record RosterRules(FieldMapping[] Mapping, RosterFilter[] Filters, string DateInputFormat);
public sealed record ValidateRosterRequest(Guid ImportId, [property: JsonRequired] int ExpectedDataRevision,
    FieldMapping[] Mapping, RosterFilter[] Filters, string DateInputFormat);
public sealed record ValidateRosterCommand(Guid BatchId, string Key, ValidateRosterRequest Request) : ICommand<JobRef>;
public sealed record CellCorrection(string RowId, string ColumnId, string Value);
public sealed record CorrectRosterRequest(Guid ImportId, [property: JsonRequired] int ExpectedDataRevision,
    CellCorrection[] Changes, string[] AcknowledgedIssueIds);
public sealed record CorrectionReceipt(Guid ImportId, int DataRevision, bool RequiresValidation);
public sealed record CorrectRosterCommand(Guid BatchId, string Key, CorrectRosterRequest Request) : ICommand<CorrectionReceipt>;
public sealed record ReviewRow(string RowId, int RecordNumber, int SourceLineStart, int SourceLineEnd,
    Dictionary<string, string> Values, string Status, string[] ReasonCodes);
public sealed record RosterIssue(string IssueId, string Scope, string Severity, string Code, string Message, string Suggestion,
    string RowId, int RecordNumber, int SourceLineStart, int SourceLineEnd, string ColumnId, string ColumnLetter,
    string ColumnHeader, string FieldKey, string RawValue, string EffectiveValue);
public sealed record ListRosterIssuesQuery(Guid BatchId, Guid ValidationId, string? Severity, string? Code, string? RowId,
    int PageNumber, int PageSize) : IQuery<PagedResponse<RosterIssue>>;
public sealed record ListRosterRowsQuery(Guid BatchId, Guid ValidationId, string? Status, int PageNumber, int PageSize) : IQuery<PagedResponse<ReviewRow>>;
