using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using SeNaSaVisits.API.Controllers;
using SeNaSaVisits.API.DTOs;
using SeNaSaVisits.Application.Common;
using SeNaSaVisits.Application.DTOs;
using SeNaSaVisits.Application.Interfaces;
using SeNaSaVisits.Application.Services;
using SeNaSaVisits.Domain.Entities;
using SeNaSaVisits.Domain.Enums;
using SeNaSaVisits.Domain.ValueObjects;

namespace SeNaSaVisits.UnitTests.API;

public sealed partial class VisitsControllerTests
{
    private const string Secret = "test-jwt-secret-not-for-production-12345";
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ExposesExactlyTheSixPythonVisitRoutesAndRequiresAuthentication()
    {
        Assert.NotNull(typeof(VisitsController).GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), true).SingleOrDefault());
        var routes = typeof(VisitsController).GetMethods()
            .SelectMany(method => method.GetCustomAttributes(typeof(HttpMethodAttribute), true).Cast<HttpMethodAttribute>()
                .SelectMany(attribute => attribute.HttpMethods.Select(verb => $"{verb} {attribute.Template ?? string.Empty}")))
            .OrderBy(route => route).ToArray();
        Assert.Equal(
        [
            "GET ", "GET {visit_id}", "PATCH {visit_id}", "POST ",
            "POST {visit_id}/cancel", "POST {visit_id}/complete"
        ], routes);
    }

    [Fact]
    public async Task OpenApiAndEndpointDataSourceExposeSixVisitsRoutesAndStrictSnakeCaseBodies()
    {
        using var factory = new VisitsApiFactory();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>() is not null)
            .ToArray();
        Assert.Equal(48, endpoints.Length);
        Assert.Equal(6, endpoints.Count(endpoint => endpoint.RoutePattern.RawText?.StartsWith("api/visits", StringComparison.Ordinal) == true));

        var swagger = await factory.CreateClient().GetStringAsync("/swagger/v1/swagger.json");
        using var document = JsonDocument.Parse(swagger);
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/visits", out var collection));
        Assert.True(paths.TryGetProperty("/api/visits/{visit_id}", out _));
        Assert.True(paths.TryGetProperty("/api/visits/{visit_id}/complete", out _));
        Assert.True(paths.TryGetProperty("/api/visits/{visit_id}/cancel", out _));
        Assert.True(collection.TryGetProperty("get", out _));
        Assert.True(collection.TryGetProperty("post", out _));
        Assert.True(paths.GetProperty("/api/visits/{visit_id}").TryGetProperty("patch", out _));
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        Assert.False(schemas.GetProperty(nameof(VisitCreateHttpRequest)).GetProperty("additionalProperties").GetBoolean());
        Assert.False(schemas.GetProperty(nameof(VisitUpdateHttpRequest)).GetProperty("additionalProperties").GetBoolean());
        Assert.Equal("date-time", schemas.GetProperty(nameof(VisitCreateHttpRequest)).GetProperty("properties").GetProperty("entry_at").GetProperty("format").GetString());
    }

    [Fact]
    public async Task ListUsesPagingFiltersSnakeCaseAndNeverReturnsVisitorContact()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_VISITS", "VIEW_VISITOR_CONTACT");
        var response = await factory.AuthenticatedClient().GetAsync(
            "/api/visits?page=1&page_size=1&status=ACTIVE&visitor_id=33&reason_id=44&date_from=2026-12-03T11%3A00%3A00Z&date_to=2026-12-03T13%3A00%3A00%2B01%3A00&search=Main&branch_id=7");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"page_size\":1", body);
        Assert.Contains("\"entry_at\":\"2026-12-03T11:30:00Z\"", body);
        Assert.DoesNotContain("phone", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("email", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("5550001122", body);
        Assert.DoesNotContain("visitor@example.test", body);
        Assert.DoesNotContain("123456789", body);
        Assert.Equal(7, factory.State.Visits.LastSearch!.BranchId);
        Assert.Equal("ACTIVE", factory.State.Visits.LastSearch.Status);
        Assert.Equal(33, factory.State.Visits.LastSearch.VisitorId);
        Assert.Equal(44, factory.State.Visits.LastSearch.ReasonId);
        Assert.Equal(DateTime.Parse("2026-12-03T11:00:00Z").ToUniversalTime(), factory.State.Visits.LastSearch.DateFromUtc);
        Assert.Equal(DateTime.Parse("2026-12-03T12:00:00Z").ToUniversalTime(), factory.State.Visits.LastSearch.DateToUtc);
        Assert.Equal(1, factory.State.Visits.LastPageSize);
    }

    [Fact]
    public async Task ListRejectsInvalidPageStatusSearchAndDateRangeWith422()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_VISITS");
        var client = factory.AuthenticatedClient();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync("/api/visits?page=0")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync("/api/visits?page_size=101")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync("/api/visits?status=PENDING")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync("/api/visits?search=" + new string('x', 101))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync("/api/visits?date_from=2026-12-04T00%3A00%3A00Z&date_to=2026-12-03T00%3A00%3A00Z")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync("/api/visits?visitor_id=not-a-number")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync("/api/visits?date_from=not-a-date")).StatusCode);
        var empty = await client.GetAsync("/api/visits?status=CANCELLED");
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        Assert.Contains("\"items\":[]", await empty.Content.ReadAsStringAsync());
        Assert.Empty(factory.State.Audit.Items);
    }

    [Fact]
    public async Task GetIsBranchScopedAndReturns404ForMissingOrForeignVisit()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_VISITS");
        var client = factory.AuthenticatedClient();

        var own = await client.GetAsync("/api/visits/501");
        var ownBody = await own.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Contains("\"branch\":{\"id\":7", ownBody);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/visits/801")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/visits/404")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync("/api/visits/not-a-number")).StatusCode);
    }

    [Fact]
    public async Task CreateReturns201UsesServerBranchAndActorAndAuditsOnce()
    {
        using var factory = new VisitsApiFactory();
        var client = factory.AuthenticatedClient();
        var forbidden = await client.PostAsync("/api/visits", Json("{\"visitor_id\":33,\"reason_id\":44}"));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Empty(factory.State.Visits.AddedVisits);
        Assert.Empty(factory.State.Audit.Items);

        factory.State.GrantRole("CREATE_VISIT");
        var response = await client.PostAsync("/api/visits", Json("""
            {"visitor_id":33,"reason_id":44,"entry_at":"2026-12-03T08:30:00-04:00","destination":"Main entrance","visited_person":"Fictional Person","notes":"purpose"}
            """));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains("\"branch\":{\"id\":7", body);
        Assert.Contains("\"registered_by\":{\"id\":77", body);
        Assert.Contains("\"entry_at\":\"2026-12-03T12:30:00Z\"", body);
        Assert.Equal(7, factory.State.Visits.LastAdded!.BranchId);
        Assert.Equal(77, factory.State.Visits.LastAdded.RegisteredByUserId);
        Assert.Equal(VisitStatus.Active, factory.State.Visits.LastAdded.Status);
        Assert.Single(factory.State.Audit.Items);
        Assert.Equal("CREATE_VISIT", factory.State.Audit.Items[0].Action);
        Assert.DoesNotContain("5550001122", body);
        Assert.DoesNotContain("visitor@example.test", body);
    }

    [Fact]
    public async Task ConfirmBadgeReturnRequiresClosedVisitAndReleasesItOnlyOnce()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("UPDATE_VISIT");
        var visit = factory.State.Visits.Find(501)!;
        visit.RegistrationDetails = new("A-085", null, "Recepción", "1", 60, null, null, []);
        visit.BadgeReturnPending = true;
        using var client = factory.AuthenticatedClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/visits/801/return-badge", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync("/api/visits/501/return-badge", null)).StatusCode);
        Assert.True(factory.State.Visits.Find(501)!.BadgeReturnPending);

        visit.CompleteAutomatically(Now);
        using var returned = await client.PostAsync("/api/visits/501/return-badge", null);
        Assert.Equal(HttpStatusCode.OK, returned.StatusCode);
        Assert.False(factory.State.Visits.Find(501)!.BadgeReturnPending);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/visits/501/return-badge", null)).StatusCode);
        Assert.Equal("RETURN_VISIT_BADGE", Assert.Single(factory.State.Audit.Items).Action);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CheckoutCanConfirmThePhysicalBadgeOrLeaveItReserved(bool returned)
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("UPDATE_VISIT");
        var visit = factory.State.Visits.Find(501)!;
        visit.RegistrationDetails = new("V-005", null, "Recepción", "1", 60, null, null, []);
        visit.BadgeReturnPending = true;
        using var client = factory.AuthenticatedClient();

        using var checkout = await client.PostAsync("/api/visits/501/complete",
            Json(returned ? """{"badge_returned":true}""" : "{}"));
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        var completed = factory.State.Visits.Find(501)!;
        Assert.Equal(VisitStatus.Completed, completed.Status);
        Assert.Equal(!returned, completed.BadgeReturnPending);
        Assert.Single(factory.State.Audit.Items, item => item.Action == "CHECKOUT_VISIT");
        Assert.Equal(returned, factory.State.Audit.Items.Any(item => item.Action == "RETURN_VISIT_BADGE"));

        if (!returned)
        {
            using var result = await client.PostAsync("/api/visits/501/return-badge", null);
            Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            Assert.False(factory.State.Visits.Find(501)!.BadgeReturnPending);
        }
    }

    [Theory]
    [InlineData("a-85", false)]
    [InlineData("A-85", false)]
    [InlineData("a085", false)]
    [InlineData("a-085", true)]
    [InlineData("A-085", true)]
    public async Task ContractorBadgeLookupIgnoresCaseButRequiresTheExactNumber(string number, bool found)
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_VISITS");
        var details = new VisitRegistrationDetails("A-085", null, "Recepción", "1", null,
            DateOnly.FromDateTime(Now.AddDays(1)), null, [], "Contratista permanente", "CONTRATISTA_PERMANENTE");
        factory.State.Visits.Find(501)!.RegistrationDetails = details;
        using var client = factory.AuthenticatedClient();
        using var response = await client.GetAsync($"/api/visits/contractor-badge?badge_number={number}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var visit = json.RootElement.GetProperty("visit");
        if (found) Assert.Equal(501, visit.GetProperty("id").GetInt64());
        else Assert.Equal(JsonValueKind.Null, visit.ValueKind);
    }

    [Fact]
    public async Task AvailableBadgesExcludeActiveAndUnreturnedBadgesInTheCurrentBranch()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("CREATE_VISIT");
        var active = factory.State.Visits.Find(501)!;
        active.RegistrationDetails = new("v-001", null, "Recepción", "1", 60, null, null, []);
        var pending = factory.State.Visits.Find(502)!;
        pending.RegistrationDetails = active.RegistrationDetails with { BadgeNumber = "V-002" };
        pending.CompleteAutomatically(Now);
        pending.BadgeReturnPending = true;
        factory.State.Visits.Find(801)!.RegistrationDetails = active.RegistrationDetails with { BadgeNumber = "V-003" };

        using var client = factory.AuthenticatedClient();
        using var response = await client.GetAsync("/api/visits/available-badges");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(48, json.RootElement.GetArrayLength());
        Assert.Equal("V-003", json.RootElement[0].GetString());
        Assert.Equal("V-050", json.RootElement[47].GetString());
    }

    [Theory]
    [InlineData(-1, false, "EXPIRED")]
    [InlineData(0, false, "VALID")]
    [InlineData(1, false, "VALID")]
    [InlineData(1, true, "CLOSED")]
    public async Task ContractorBadgeReportsValidityIndependentlyOfCheckout(int endOffset, bool closed, string expected)
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_VISITS");
        var visit = factory.State.Visits.Find(501)!;
        visit.RegistrationDetails = new("A-085", null, "Recepción", "1", null,
            DateOnly.FromDateTime(Now.AddHours(-4)).AddDays(endOffset), null, [], "Contratista permanente", "CONTRATISTA_PERMANENTE");
        if (closed) visit.Complete(77, Now);

        using var client = factory.AuthenticatedClient();
        using var response = await client.GetAsync("/api/visits/contractor-badge?badge_number=A-085");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(expected, json.RootElement.GetProperty("status").GetString());
        Assert.Equal(501, json.RootElement.GetProperty("visit").GetProperty("id").GetInt64());
        Assert.Equal(7, factory.State.Visits.LastSearch!.BranchId);
    }

    [Theory]
    [InlineData("V-001", 201)]
    [InlineData("v-050", 201)]
    [InlineData("V-000", 422)]
    [InlineData("V-051", 422)]
    [InlineData("A-045", 422)]
    [InlineData("V045", 422)]
    [InlineData("V-05", 422)]
    [InlineData("V-0501", 422)]
    [InlineData(null, 422)]
    [InlineData("", 422)]
    public async Task CreateValidatesAndReturnsStructuredRegistrationDetails(string? badge, int status)
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("CREATE_VISIT");
        using var client = factory.AuthenticatedClient();
        var response = await client.PostAsync("/api/visits", Json($$"""
            {"visitor_id":33,"reason_id":44,"visited_person":"Anfitrión de prueba",
             "registration_details":{"badge_number":{{JsonSerializer.Serialize(badge)}},"management":"Operaciones",
             "department":"Recepción","floor":"2","estimated_minutes":60,
             "equipment":[{"type":"Laptop","brand":"Marca","model":"Modelo","serial":"Serie"}]}
            }
            """));
        Assert.Equal((HttpStatusCode)status, response.StatusCode);
        if (status == 201)
        {
            var details = Assert.Single(factory.State.Visits.AddedVisits).RegistrationDetails!;
            Assert.Equal(badge!.ToUpperInvariant(), details.BadgeNumber);
            Assert.Equal("Serie", Assert.Single(details.Equipment).Serial);
            Assert.Contains("\"registration_details\"", await response.Content.ReadAsStringAsync());
        }
        else
            Assert.Empty(factory.State.Visits.AddedVisits);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"visitor_id\":null,\"reason_id\":44}")]
    [InlineData("{\"visitor_id\":33,\"reason_id\":44,\"entry_at\":17}")]
    [InlineData("{\"visitor_id\":33,\"reason_id\":44,\"entry_at\":\"not-a-date\"}")]
    [InlineData("{\"visitor_id\":33,\"reason_id\":44,\"destination\":17}")]
    [InlineData("{\"visitor_id\":33,\"reason_id\":44,\"branch_id\":8}")]
    [InlineData("{\"visitor_id\":33,\"reason_id\":44")]
    public async Task CreateRejectsMissingWrongTypedMalformedAndUnknownFields(string payload)
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("CREATE_VISIT");
        var response = await factory.AuthenticatedClient().PostAsync("/api/visits", Json(payload));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Empty(factory.State.Visits.AddedVisits);
        Assert.Empty(factory.State.Audit.Items);
    }

    [Fact]
    public async Task CreateReturnsNotFoundForMissingReferencesAnd422ForInactiveReferences()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("CREATE_VISIT");
        var client = factory.AuthenticatedClient();

        factory.State.References.MissingVisitor = true;
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/visits", Json("{\"visitor_id\":33,\"reason_id\":44}") )).StatusCode);
        factory.State.References.MissingVisitor = false;
        factory.State.References.VisitorActive = false;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsync("/api/visits", Json("{\"visitor_id\":33,\"reason_id\":44}") )).StatusCode);
        factory.State.References.VisitorActive = true;
        factory.State.References.MissingReason = true;
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/visits", Json("{\"visitor_id\":33,\"reason_id\":44}") )).StatusCode);
        factory.State.References.MissingReason = false;
        factory.State.References.ReasonActive = false;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsync("/api/visits", Json("{\"visitor_id\":33,\"reason_id\":44}") )).StatusCode);
        Assert.Empty(factory.State.Visits.AddedVisits);
        Assert.Equal("BLOCKED_VISITOR_ENTRY", Assert.Single(factory.State.Audit.Items).Action);
    }

    [Fact]
    public async Task PatchPreservesOmittedFieldsClearsNullableTextAndRejectsNullReason()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("UPDATE_VISIT");
        var client = factory.AuthenticatedClient();

        var patched = await client.PatchAsync("/api/visits/501", Json("""
            {"destination":null,"notes":"updated"}
            """));
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        Assert.Null(factory.State.Visits.Find(501)!.Destination);
        Assert.Equal("updated", factory.State.Visits.Find(501)!.Notes);
        Assert.Equal("Fictional Person", factory.State.Visits.Find(501)!.VisitedPerson);
        Assert.Equal("UPDATE_VISIT", factory.State.Audit.Items[^1].Action);

        var nullReason = await client.PatchAsync("/api/visits/501", Json("{\"reason_id\":null}"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nullReason.StatusCode);
        Assert.Equal(1, factory.State.Audit.Items.Count(item => item.Action == "UPDATE_VISIT"));
        var empty = await client.PatchAsync("/api/visits/501", Json("{}"));
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        var unknown = await client.PatchAsync("/api/visits/501", Json("{\"branch_id\":8}"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
    }

    [Fact]
    public async Task CompleteAndCancelUseApplicationTransitionsAndRejectTerminalReplays()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("UPDATE_VISIT");
        var client = factory.AuthenticatedClient();

        var completed = await client.PostAsync("/api/visits/501/complete", Json("{}"));
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.Contains("\"status\":\"COMPLETED\"", await completed.Content.ReadAsStringAsync());
        Assert.Equal(Now, factory.State.Visits.Find(501)!.ExitAt);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync("/api/visits/501/complete", Json("{}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync("/api/visits/501/cancel", Json("{\"cancellation_reason\":\"no show\"}") )).StatusCode);

        var cancelled = await client.PostAsync("/api/visits/502/cancel", Json("{\"cancellation_reason\":\" no   show \"}"));
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal(VisitStatus.Cancelled, factory.State.Visits.Find(502)!.Status);
        Assert.Equal("no show", factory.State.Visits.Find(502)!.CancellationReason);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync("/api/visits/502/cancel", Json("{\"cancellation_reason\":\"again\"}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync("/api/visits/502/complete", Json("{}"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PatchAsync("/api/visits/502", Json("{\"notes\":\"late\"}") )).StatusCode);
        Assert.Equal(2, factory.State.Audit.Items.Count(item => item.Action is "CHECKOUT_VISIT" or "CANCEL_VISIT"));
    }

    [Fact]
    public async Task CompletionDateBeforeEntryAndInvalidCancellationReasonReturn422WithoutAudit()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("UPDATE_VISIT");
        var client = factory.AuthenticatedClient();

        var tooEarly = await client.PostAsync("/api/visits/501/complete", Json("{\"exit_at\":\"2026-12-03T10:00:00Z\"}"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooEarly.StatusCode);
        Assert.Equal("ACTIVE", factory.State.Visits.Find(501)!.Status.ToString().ToUpperInvariant());
        foreach (var payload in new[] { "{}", "{\"cancellation_reason\":null}", "{\"cancellation_reason\":\"\"}", "{\"cancellation_reason\":\"   \"}", "{\"cancellation_reason\":17}" })
        {
            var response = await client.PostAsync("/api/visits/501/cancel", Json(payload));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        }
        Assert.Empty(factory.State.Audit.Items);
    }

    [Fact]
    public async Task BranchAUserCannotReadOrMutateBranchBAndClientFiltersCannotExpandListScope()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_VISITS", "UPDATE_VISIT");
        var client = factory.AuthenticatedClient();

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/visits?branch_id=8")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/visits/501?branch_id=8")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PatchAsync("/api/visits/501?branch_id=8", Json("{}"))).StatusCode);
        var list = await client.GetAsync("/api/visits");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var body = await list.Content.ReadAsStringAsync();
        Assert.Contains("\"id\":501", body);
        Assert.DoesNotContain("\"id\":801", body);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/visits/801")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsync("/api/visits/801", Json("{\"notes\":\"attack\"}") )).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/visits/801/complete", Json("{}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/visits/801/cancel", Json("{\"cancellation_reason\":\"attack\"}") )).StatusCode);
        Assert.Equal(VisitStatus.Active, factory.State.Visits.Find(801)!.Status);
        Assert.Empty(factory.State.Audit.Items);
    }

    [Fact]
    public async Task MissingInvalidExpiredAndInactiveUserTokensAreRejected()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_VISITS");
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/visits")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.BearerClient("not-a-jwt").GetAsync("/api/visits")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.BearerClient(Token(expired: true)).GetAsync("/api/visits")).StatusCode);
        factory.State.Users.IsActive = false;
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.BearerClient(Token()).GetAsync("/api/visits")).StatusCode);
    }

    [Fact]
    public async Task PermissionServiceEnforcesBranchRoleAllowDenyAndDoesNotConvertGlobalScope()
    {
        using var factory = new VisitsApiFactory();
        var client = factory.AuthenticatedClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/visits")).StatusCode);

        factory.State.GrantRole("VIEW_VISITS");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/visits")).StatusCode);
        factory.State.AddDirectGrant("VIEW_VISITS", PermissionEffect.Deny, branchId: 7);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/visits")).StatusCode);
        factory.State.ClearDirectGrants();
        factory.State.AddDirectGrant("VIEW_VISITS", PermissionEffect.Allow, branchId: 7);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/visits")).StatusCode);

        factory.State.ClearDirectGrants();
        factory.State.SetScope("VIEW_VISITS", PermissionScope.Global);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/visits")).StatusCode);
        factory.State.SetScope("VIEW_VISITS", PermissionScope.Branch);
        factory.State.Assignments.HasCurrentAssignment = false;
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/visits")).StatusCode);
        factory.State.Assignments.HasCurrentAssignment = true;
        factory.State.Assignments.BranchIsActive = false;
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/visits")).StatusCode);
    }

    [Fact]
    public async Task ConditionalConflictReturns409WithoutInternalMarkerOrAuditAndDoesNotCommit()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("UPDATE_VISIT");
        factory.State.Visits.ConditionalConflict = true;

        var response = await factory.AuthenticatedClient().PostAsync("/api/visits/501/complete", Json("{}"));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.DoesNotContain("51001", body);
        Assert.DoesNotContain("SQL", body, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(factory.State.Audit.Items);
        Assert.False(factory.State.Transactions.LastCommitted);
        Assert.Equal(VisitStatus.Active, factory.State.Visits.Find(501)!.Status);
    }

    [Fact]
    public async Task AuditFailureRollsBackVisitUpdateAndReturnsSanitized500()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("UPDATE_VISIT");
        factory.State.Audit.FailWrites = true;

        var response = await factory.AuthenticatedClient().PostAsync("/api/visits/501/complete", Json("{}"));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("unexpected error", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SQL", body, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(factory.State.Audit.Items);
        Assert.False(factory.State.Transactions.LastCommitted);
        Assert.Equal(VisitStatus.Active, factory.State.Visits.Find(501)!.Status);
    }

    [Fact]
    public async Task PersistenceTimeoutUsesCentral503ResponseWithoutSensitiveInformation()
    {
        using var factory = new VisitsApiFactory();
        factory.State.GrantRole("VIEW_VISITS");
        factory.State.Visits.FailSearch = true;

        var response = await factory.AuthenticatedClient().GetAsync("/api/visits");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("connection string", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password", body, StringComparison.OrdinalIgnoreCase);
    }

    private static StringContent Json(string value) => new(value, Encoding.UTF8, "application/json");

    private static string Token(bool expired = false)
    {
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(
            claims: [new Claim("sub", "77"), new Claim("type", "access")],
            notBefore: expired ? now.AddMinutes(-20) : now.AddMinutes(-1),
            expires: expired ? now.AddMinutes(-10) : now.AddMinutes(10),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private sealed class VisitsApiFactory : WebApplicationFactory<Program>
    {
        public VisitsTestState State { get; } = new();

        public HttpClient AuthenticatedClient() => BearerClient(Token());

        public HttpClient BearerClient(string token)
        {
            var client = CreateClient();
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Jwt:SecretKey", Secret);
            builder.UseSetting("Jwt:Algorithm", "HS256");
            builder.UseSetting("Jwt:AccessTokenExpireMinutes", "30");
            builder.UseSetting("SqlServer:ConnectionString", "Server=unused;Database=unused;Integrated Security=True;TrustServerCertificate=True");
            builder.ConfigureTestServices(services =>
            {
                ConfigureDatabaseHealthDouble(services, State.DatabaseHealth);
                services.RemoveAll<IUserRepository>();
                services.AddSingleton<IUserRepository>(State.Users);
                services.RemoveAll<IVisitRepository>();
                services.AddSingleton<IVisitRepository>(State.Visits);
                services.RemoveAll<IVisitReferenceReader>();
                services.AddSingleton<IVisitReferenceReader>(State.References);
                services.RemoveAll<IPermissionDataSource>();
                services.AddSingleton<IPermissionDataSource>(State.Permissions);
                services.RemoveAll<IBranchAssignmentReader>();
                services.AddSingleton<IBranchAssignmentReader>(State.Assignments);
                services.RemoveAll<ITransactionRunner>();
                services.AddSingleton<ITransactionRunner>(State.Transactions);
                services.RemoveAll<IAuditWriter>();
                services.AddSingleton<IAuditWriter>(State.Audit);
                services.RemoveAll<IAuditReader>();
                services.AddSingleton<IAuditReader>(State.AuditReader);
                services.RemoveAll<IBranchConfigurationStore>();
                services.AddSingleton<IBranchConfigurationStore, FakeBranchConfiguration>();
                services.RemoveAll<IDashboardReader>();
                services.AddSingleton<IDashboardReader>(State.Dashboard);
                services.RemoveAll<IVisitReportReader>();
                services.AddSingleton<IVisitReportReader>(State.Reports);
                services.RemoveAll<IClock>();
                services.AddSingleton<IClock>(new FakeClock());
                services.RemoveAll<VisitManagementService>();
                services.AddScoped<VisitManagementService>();
            });
        }
    }

    private sealed class VisitsTestState
    {
        public FakeUsers Users { get; } = new();
        public FakeVisitRepository Visits { get; } = new();
        public FakeVisitReferences References { get; } = new();
        public FakePermissions Permissions { get; } = new();
        public FakeAssignments Assignments { get; } = new();
        public FakeTransactions Transactions { get; } = new();
        public FakeAudit Audit { get; } = new();
        public FakeAuditReader AuditReader { get; } = new();
        public DashboardReadDouble Dashboard { get; } = new();
        public VisitReportReadDouble Reports { get; } = new();
        public DatabaseHealthDouble DatabaseHealth { get; } = new();

        public VisitsTestState()
        {
            Visits.Transactions = Transactions;
            Audit.Transactions = Transactions;
        }

        public void GrantRole(params string[] codes)
        {
            foreach (var code in codes)
            {
                Permissions.SetScope(code, PermissionScope.Branch);
                Permissions.RoleGrants.Add(code);
            }
        }

        public void SetScope(string code, PermissionScope scope) => Permissions.SetScope(code, scope);
        public void ClearDirectGrants() => Permissions.DirectGrants.Clear();
        public void AddDirectGrant(string code, PermissionEffect effect, long? branchId)
        {
            var permission = Permissions.GetOrCreate(code);
            Permissions.DirectGrants.Add(new UserPermission
            {
                UserId = 77, PermissionId = permission.Id, BranchId = branchId, Effect = effect,
                ValidFrom = Now.AddDays(-1), AssignedByUserId = 1, IsActive = true
            });
        }
    }

    private sealed class FakeUsers : IUserRepository
    {
        public Task LockAdministrationAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public bool IsActive { get; set; } = true;
        public void GrantSuperAdministrator() => user.UserRoles.Add(new UserRole
        {
            Role = new Role { Code = "SUPER_ADMIN", Name = "Superadministrador" }
        });
        private readonly User user = new() { Id = 77, Username = "fictional-actor", FirstName = "Test", LastName = "Actor", PasswordHash = "not-used", IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        public Task<User?> GetByIdAsync(long userId, CancellationToken cancellationToken) => Task.FromResult<User?>(userId == user.Id && IsActive ? user : null);
        public Task<(IReadOnlyList<User> Items, int Total)> SearchAsync(UserSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> UsernameExistsAsync(string username, long? excludingUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> EmailExistsAsync(string email, long? excludingUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> EmployeeCodeExistsAsync(string employeeCode, long? excludingUserId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task AddAsync(User user, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SaveChangesAsync(User user, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakePermissions : IPermissionDataSource
    {
        private readonly Dictionary<string, Permission> permissions = new(StringComparer.Ordinal);
        public HashSet<string> RoleGrants { get; } = [];
        public bool SuperAdministrator { get; set; }

        public Task<bool> HasActiveRoleAsync(long userId, string roleCode, CancellationToken cancellationToken) =>
            Task.FromResult(SuperAdministrator && roleCode == "SUPER_ADMIN");
        public List<UserPermission> DirectGrants { get; } = [];
        public bool UserActive { get; set; } = true;

        public Permission GetOrCreate(string code)
        {
            if (!permissions.TryGetValue(code, out var item))
            {
                item = new Permission { Id = permissions.Count + 1, Code = code, Name = code, Resource = "visits", Action = "test", Scope = PermissionScope.Branch, IsActive = true };
                permissions.Add(code, item);
            }
            return item;
        }

        public void SetScope(string code, PermissionScope scope) => GetOrCreate(code).Scope = scope;
        public Task<bool?> GetUserActiveAsync(long userId, CancellationToken cancellationToken) => Task.FromResult<bool?>(UserActive && userId == 77);
        public Task<Permission?> GetPermissionAsync(string code, CancellationToken cancellationToken) => Task.FromResult(permissions.GetValueOrDefault(code));
        public Task<IReadOnlyCollection<UserPermission>> GetDirectGrantsAsync(long userId, long permissionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<UserPermission>>(DirectGrants.Where(grant => grant.UserId == userId && grant.PermissionId == permissionId).ToArray());
        public Task<bool> HasActiveRoleGrantAsync(long userId, long permissionId, CancellationToken cancellationToken) =>
            Task.FromResult(permissions.Values.SingleOrDefault(item => item.Id == permissionId) is { } permission && RoleGrants.Contains(permission.Code));
    }

    private sealed class FakeAssignments : IBranchAssignmentReader
    {
        public bool HasCurrentAssignment { get; set; } = true;
        public bool BranchIsActive { get; set; } = true;
        public long BranchId { get; set; } = 7;
        public Task<IReadOnlyList<CurrentBranchAssignment>> GetCurrentAssignmentsAsync(long userId, DateTime atUtc, CancellationToken cancellationToken)
        {
            if (!HasCurrentAssignment) return Task.FromResult<IReadOnlyList<CurrentBranchAssignment>>([]);
            var branch = new Branch { Id = BranchId, Code = $"B{BranchId}", Name = $"Branch {BranchId}", BranchTypeId = 1, IsActive = BranchIsActive, CreatedAt = Now, UpdatedAt = Now };
            var assignment = new UserBranchAssignment { Id = BranchId + 100, UserId = userId, BranchId = BranchId, Branch = branch, AssignedByUserId = 1, ValidFrom = atUtc.AddDays(-1), Status = UserBranchAssignmentStatus.Active, CreatedAt = Now, UpdatedAt = Now };
            return Task.FromResult<IReadOnlyList<CurrentBranchAssignment>>([new CurrentBranchAssignment(assignment, BranchIsActive)]);
        }
    }

    private sealed class FakeVisitReferences : IVisitReferenceReader
    {
        public bool MissingVisitor { get; set; }
        public bool VisitorActive { get; set; } = true;
        public bool MissingReason { get; set; }
        public bool ReasonActive { get; set; } = true;

        public Task<Visitor?> GetVisitorAsync(long visitorId, CancellationToken cancellationToken) => Task.FromResult<Visitor?>(!MissingVisitor && visitorId == 33
            ? new Visitor { Id = 33, Identification = VisitorIdentification.From("123456789"), FirstName = "Fictional", LastName = "Visitor", Phone = "5550001122", Email = "visitor@example.test", Company = "Example", IsActive = VisitorActive, CreatedAt = Now, UpdatedAt = Now,
                VisitorType = new VisitorType { Code = "CIUDADANO", Name = "Ciudadano", IsActive = true } }
            : null);
        public Task<VisitReason?> GetReasonAsync(long reasonId, CancellationToken cancellationToken) => Task.FromResult<VisitReason?>(!MissingReason && reasonId == 44
            ? new VisitReason { Id = 44, Code = "PURPOSE", Name = "Visit purpose", IsActive = ReasonActive, CreatedAt = Now, UpdatedAt = Now }
            : null);
        public Task<Branch?> GetBranchAsync(long branchId, CancellationToken cancellationToken) => Task.FromResult<Branch?>(branchId is 7 or 8
            ? new Branch { Id = branchId, Code = $"B{branchId}", Name = $"Branch {branchId}", BranchTypeId = 1, IsActive = true, CreatedAt = Now, UpdatedAt = Now }
            : null);
        public Task<User?> GetUserAsync(long userId, CancellationToken cancellationToken) => Task.FromResult<User?>(userId == 77
            ? new User { Id = 77, Username = "fictional-actor", FirstName = "Test", LastName = "Actor", PasswordHash = "not-used", IsActive = true, CreatedAt = Now, UpdatedAt = Now }
            : null);
    }

    private sealed class FakeVisitRepository : IVisitRepository
    {
        private readonly Dictionary<long, Visit> store = new() { [501] = NewVisit(501, 7), [502] = NewVisit(502, 7), [801] = NewVisit(801, 8) };
        public FakeTransactions? Transactions { get; set; }
        public VisitSearchCriteria? LastSearch { get; private set; }
        public int LastPageSize { get; private set; }
        public bool ConditionalConflict { get; set; }
        public bool FailSearch { get; set; }
        public List<Visit> AddedVisits { get; } = [];
        public Visit? LastAdded => AddedVisits.LastOrDefault();
        public Visit? Find(long id) => store.GetValueOrDefault(id);

        public Task<IReadOnlyList<string>> GetReservedBadgeNumbersAsync(long branchId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>(store.Values
                .Where(visit => visit.BranchId == branchId && (visit.Status == VisitStatus.Active || visit.BadgeReturnPending))
                .Select(visit => visit.RegistrationDetails?.BadgeNumber).OfType<string>().ToArray());

        public Task<Visit?> GetInBranchAsync(long visitId, long branchId, CancellationToken cancellationToken) => Task.FromResult<Visit?>(
            store.TryGetValue(visitId, out var visit) && visit.BranchId == branchId ? Clone(visit) : null);
        public Task<Visit?> GetForUpdateInBranchAsync(long visitId, long branchId, IApplicationTransaction transaction, CancellationToken cancellationToken)
        {
            if (transaction is not FakeTransactionScope) throw new InvalidOperationException("Invalid test transaction scope.");
            return GetInBranchAsync(visitId, branchId, cancellationToken);
        }
        public Task<(IReadOnlyList<Visit> Items, int Total)> SearchInBranchAsync(VisitSearchCriteria criteria, int page, int pageSize, CancellationToken cancellationToken)
        {
            if (FailSearch) throw new TimeoutException("Fictional persistence timeout.");
            LastSearch = criteria;
            LastPageSize = pageSize;
            var query = store.Values.Where(visit => visit.BranchId == criteria.BranchId);
            if (criteria.Status is not null) query = query.Where(visit => visit.Status.ToString().ToUpperInvariant() == criteria.Status);
            if (criteria.VisitorId is not null) query = query.Where(visit => visit.VisitorId == criteria.VisitorId);
            if (criteria.ReasonId is not null) query = query.Where(visit => visit.ReasonId == criteria.ReasonId);
            if (criteria.DateFromUtc is not null) query = query.Where(visit => visit.EntryAt >= criteria.DateFromUtc);
            if (criteria.DateToUtc is not null) query = query.Where(visit => visit.EntryAt < criteria.DateToUtc);
            if (criteria.BadgeNumber is not null) query = query.Where(visit => visit.Visitor!.IsActive &&
                string.Equals(visit.RegistrationDetails?.BadgeNumber, criteria.BadgeNumber, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(criteria.Search)) query = query.Where(visit => (visit.Destination ?? "").Contains(criteria.Search, StringComparison.OrdinalIgnoreCase));
            var all = query.OrderByDescending(visit => visit.EntryAt).ThenByDescending(visit => visit.Id).ToArray();
            return Task.FromResult(((IReadOnlyList<Visit>)all.Skip((page - 1) * pageSize).Take(pageSize).Select(Clone).ToArray(), all.Length));
        }
        public Task AddAsync(Visit visit, CancellationToken cancellationToken)
        {
            var transaction = Transactions?.Current ?? throw new InvalidOperationException("Create must use transaction.");
            var id = store.Keys.Max() + 1;
            visit.Id = id;
            store.Add(id, Clone(visit));
            AddedVisits.Add(Clone(visit));
            transaction.EnlistRollback(() => { store.Remove(id); AddedVisits.RemoveAll(item => item.Id == id); });
            return Task.CompletedTask;
        }
        public Task<bool> SaveChangesAsync(Visit visit, VisitStatus expectedStatus, IApplicationTransaction transaction, CancellationToken cancellationToken)
        {
            if (transaction is not FakeTransactionScope scope) throw new InvalidOperationException("Invalid test transaction scope.");
            if (ConditionalConflict || !store.TryGetValue(visit.Id, out var existing) || existing.BranchId != visit.BranchId || existing.Status != expectedStatus)
                return Task.FromResult(false);
            var prior = Clone(existing);
            scope.EnlistRollback(() => store[visit.Id] = prior);
            store[visit.Id] = Clone(visit);
            return Task.FromResult(true);
        }

        private static Visit NewVisit(long id, long branchId)
        {
            var branch = new Branch { Id = branchId, Code = $"B{branchId}", Name = $"Branch {branchId}", BranchTypeId = 1, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
            var user = new User { Id = 77, Username = "fictional-actor", FirstName = "Test", LastName = "Actor", PasswordHash = "not-used", IsActive = true, CreatedAt = Now, UpdatedAt = Now };
            var visitor = new Visitor { Id = 33, Identification = VisitorIdentification.From("123456789"), FirstName = "Fictional", LastName = "Visitor", Phone = "5550001122", Email = "visitor@example.test", Company = "Example", IsActive = true, CreatedAt = Now, UpdatedAt = Now };
            var reason = new VisitReason { Id = 44, Code = "PURPOSE", Name = "Visit purpose", IsActive = true, CreatedAt = Now, UpdatedAt = Now };
            return new Visit { Id = id, VisitorId = 33, Visitor = visitor, BranchId = branchId, Branch = branch, RegisteredByUserId = 77, RegisteredBy = user, EntryAt = Now.AddMinutes(-30), ReasonId = 44, Reason = reason, Destination = "Main", VisitedPerson = "Fictional Person", Notes = "initial", CreatedAt = Now.AddHours(-1), UpdatedAt = Now.AddHours(-1) };
        }

        private static Visit Clone(Visit source)
        {
            var visitor = new Visitor { Id = source.Visitor!.Id, Identification = source.Visitor.Identification, FirstName = source.Visitor.FirstName, LastName = source.Visitor.LastName, Phone = source.Visitor.Phone, Email = source.Visitor.Email, Company = source.Visitor.Company, IsActive = source.Visitor.IsActive, CreatedAt = source.Visitor.CreatedAt, UpdatedAt = source.Visitor.UpdatedAt };
            var branch = new Branch { Id = source.Branch!.Id, Code = source.Branch.Code, Name = source.Branch.Name, BranchTypeId = source.Branch.BranchTypeId, IsActive = source.Branch.IsActive, CreatedAt = source.Branch.CreatedAt, UpdatedAt = source.Branch.UpdatedAt };
            var user = new User { Id = source.RegisteredBy!.Id, Username = source.RegisteredBy.Username, FirstName = source.RegisteredBy.FirstName, LastName = source.RegisteredBy.LastName, PasswordHash = "not-used", IsActive = source.RegisteredBy.IsActive, CreatedAt = source.RegisteredBy.CreatedAt, UpdatedAt = source.RegisteredBy.UpdatedAt };
            var reason = new VisitReason { Id = source.Reason!.Id, Code = source.Reason.Code, Name = source.Reason.Name, IsActive = source.Reason.IsActive, CreatedAt = source.Reason.CreatedAt, UpdatedAt = source.Reason.UpdatedAt };
            var result = new Visit { Id = source.Id, VisitorId = source.VisitorId, Visitor = visitor, BranchId = source.BranchId, Branch = branch, RegisteredByUserId = source.RegisteredByUserId, RegisteredBy = user, EntryAt = source.EntryAt, ReasonId = source.ReasonId, Reason = reason, Destination = source.Destination, VisitedPerson = source.VisitedPerson, Notes = source.Notes, CreatedAt = source.CreatedAt, UpdatedAt = source.UpdatedAt, RegistrationDetails = source.RegistrationDetails };
            result.BadgeReturnPending = source.BadgeReturnPending;
            if (source.Status == VisitStatus.Completed)
            {
                if (source.CompletedByUserId is { } completedBy) result.Complete(completedBy, source.ExitAt!.Value);
                else result.CompleteAutomatically(source.ExitAt!.Value);
                result.CompletedBy = source.CompletedBy;
            }
            else if (source.Status == VisitStatus.Cancelled) { result.Cancel(source.CancelledByUserId!.Value, source.CancelledAt!.Value, source.CancellationReason!); result.CancelledBy = source.CancelledBy; }
            return result;
        }
    }

    private sealed class FakeTransactions : ITransactionRunner
    {
        public FakeTransactionScope? Current { get; private set; }
        public bool LastCommitted { get; private set; }
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken) =>
            ExecuteWithTransactionAsync((_, token) => operation(token), cancellationToken);
        public async Task<T> ExecuteWithTransactionAsync<T>(Func<IApplicationTransaction, CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
        {
            var scope = new FakeTransactionScope();
            Current = scope;
            LastCommitted = false;
            try
            {
                var result = await operation(scope, cancellationToken);
                LastCommitted = true;
                return result;
            }
            catch
            {
                scope.Rollback();
                throw;
            }
            finally { Current = null; }
        }
    }

    private sealed class FakeTransactionScope : IApplicationTransaction
    {
        private readonly List<Action> rollback = [];
        public void EnlistRollback(Action action) => rollback.Add(action);
        public void Rollback() { for (var index = rollback.Count - 1; index >= 0; index--) rollback[index](); }
    }

    private sealed class FakeAudit : IAuditWriter
    {
        public List<AuditLog> Items { get; } = [];
        public bool FailWrites { get; set; }
        public FakeTransactions? Transactions { get; set; }
        public Task AppendAsync(AuditLog auditLog, CancellationToken cancellationToken, IApplicationTransaction? transaction = null)
        {
            if (FailWrites) throw new InvalidOperationException("Fictional audit failure.");
            Items.Add(auditLog);
            var scope = transaction as FakeTransactionScope ?? Transactions?.Current;
            scope?.EnlistRollback(() => Items.Remove(auditLog));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeClock : IClock { public DateTime UtcNow => Now; }
}
