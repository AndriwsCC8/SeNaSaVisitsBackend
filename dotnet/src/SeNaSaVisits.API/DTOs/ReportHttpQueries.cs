using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using SeNaSaVisits.Application.DTOs;

namespace SeNaSaVisits.API.DTOs;

public class ReportDateQuery
{
    [FromQuery(Name = "date_from")] public DateTime? DateFrom { get; set; }
    [FromQuery(Name = "date_to")] public DateTime? DateTo { get; set; }
}

public sealed class VisitReportHttpQuery : ReportDateQuery
{
    [FromQuery(Name = "status")]
    [DisplayFormat(ConvertEmptyStringToNull = false)]
    public string? Status { get; set; }

    [FromQuery(Name = "reason_id")] public long? ReasonId { get; set; }
    [FromQuery(Name = "visitor_id")] public long? VisitorId { get; set; }
    [FromQuery(Name = "registered_by_user_id")] public long? RegisteredByUserId { get; set; }
    [FromQuery(Name = "branch_id")] public long? BranchId { get; set; }
    [FromQuery(Name = "search")] public string? Search { get; set; }

    public VisitReportFilters ToFilters() =>
        new(Status, ReasonId, VisitorId, RegisteredByUserId, BranchId, DateFrom, DateTo, Search);
}
