using System.Net;
using System.Text;
using System.Text.Json;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Schedules;
using Cantibeam.Import.Songs;

namespace Cantibeam.App.Tests.ViewModels;

public class PlanningCenterScheduleTests
{
    [Fact]
    public Task The_picker_finds_plans_or_says_what_went_wrong() => UI.Run(async () =>
    {
        var vm = new PlanPickerViewModel(new PlanningCenterPlans(() => new FakeServer()), "app");
        Assert.False(vm.FindPlansCommand.CanExecute(null)); // no secret yet
        Assert.Contains("api.planningcenteronline.com", vm.TokenHelp, StringComparison.Ordinal);
        vm.Secret = "secret";
        await vm.FindPlansCommand.ExecuteAsync(null);
        Assert.Equal("Upcoming plans: 1", vm.Status);
        Assert.True(vm.CanChoose);
        Assert.Equal(new PlanChoice("app", "secret", vm.Plans[0]), vm.Choice);

        var rejected = new PlanPickerViewModel(new PlanningCenterPlans(() => new FakeServer { Reject = true }), "app") { Secret = "wrong" };
        await rejected.FindPlansCommand.ExecuteAsync(null);
        Assert.StartsWith("Planning Center did not accept", rejected.Status, StringComparison.Ordinal);
        Assert.Empty(rejected.Plans);
        Assert.Null(rejected.Choice);

        var none = new PlanPickerViewModel(new PlanningCenterPlans(() => new FakeServer { NoPlans = true }), "app") { Secret = "s" };
        await none.FindPlansCommand.ExecuteAsync(null);
        Assert.Equal("No upcoming plans were found.", none.Status);
    });

    [Fact]
    public Task A_chosen_plan_replaces_the_schedule_and_reports_what_it_could_not_find() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        vm.PlanningCenter = new PlanningCenterPlans(() => new FakeServer());
        await vm.NewScheduleFromPlanningCenterCommand.ExecuteAsync(null); // cancelled

        h.Dialogs.PlanPick = async picker =>
        {
            picker.ApplicationId = " app ";
            picker.Secret = "secret";
            await picker.FindPlansCommand.ExecuteAsync(null);
        };
        await vm.NewScheduleFromPlanningCenterCommand.ExecuteAsync(null);
        Assert.Equal(["Welcome", "Visiting Song"], vm.ScheduleItems.Select(i => i.Title));
        Assert.True(vm.Document.IsModified);
        Assert.Contains("Visiting Song", vm.ScheduleReport, StringComparison.Ordinal);
        Assert.StartsWith("Made a schedule from “Sunday – 15 December 2026”", vm.StatusText, StringComparison.Ordinal);
        Assert.Equal("app", h.Settings.PlanningCenterApplicationId);

        // Stopped while reading.
        h.Dialogs.StopProgress = true;
        h.Dialogs.ConfirmResults.Enqueue(true);
        vm.InsertItem(new TextItem("Keep", "me"), 0);
        await vm.NewScheduleFromPlanningCenterCommand.ExecuteAsync(null);
        Assert.Equal("Keep", vm.ScheduleItems[0].Title);
        h.Dialogs.StopProgress = false;

        // The plan cannot be read.
        vm.PlanningCenter = new PlanningCenterPlans(() => new FakeServer { FailItems = true });
        h.Dialogs.ConfirmResults.Enqueue(true);
        await vm.NewScheduleFromPlanningCenterCommand.ExecuteAsync(null);
        Assert.Contains(h.Dialogs.Messages, m => m.Title == "The plan could not be read");
    });

    /// <summary>One service type with one plan of two items.</summary>
    internal sealed class FakeServer : HttpMessageHandler
    {
        public bool Reject { get; init; }

        public bool NoPlans { get; init; }

        public bool FailItems { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery;
            if (Reject)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }

            if (FailItems && path.Contains("/items", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            object body = path switch
            {
                _ when path.StartsWith("/services/v2/service_types?", StringComparison.Ordinal) => new { data = new object[] { new { id = "1", attributes = new { name = "Sunday" } } } },
                _ when path.Contains("/plans?", StringComparison.Ordinal) && !NoPlans => new { data = new object[] { new { id = "5", attributes = new { title = "", dates = "15 December 2026", sort_date = "2026-12-15T10:00:00Z" } } } },
                _ when path.Contains("/items?", StringComparison.Ordinal) => new
                {
                    data = new object[]
                    {
                        new { id = "a", attributes = new { title = "Welcome", item_type = "item", description = "", sequence = 1 } },
                        new
                        {
                            id = "b",
                            attributes = new { title = "Visiting Song", item_type = "song", description = "", sequence = 2 },
                            relationships = new { song = new { data = new { type = "Song", id = "s" } }, arrangement = new { data = new { type = "Arrangement", id = "r" } } },
                        },
                    },
                    included = new object[]
                    {
                        new { id = "s", type = "Song", attributes = new { title = "Visiting Song" } },
                        new { id = "r", type = "Arrangement", attributes = new { lyrics = "Verse 1\nVisit us" } },
                    },
                },
                _ => new { data = Array.Empty<object>() },
            };

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            });
        }
    }
}
