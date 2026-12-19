using System.Net;
using System.Net.Http.Json;
using Avalonia.Controls;
using Cantibeam.App.Services;
using Cantibeam.App.Tests.ViewModels;
using Cantibeam.App.ViewModels;
using Cantibeam.App.Views;
using Cantibeam.Core.Schedules;

namespace Cantibeam.App.Tests.Services;

public class QuestionTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 10, 0, 0);

    [Fact]
    public void A_phone_can_send_so_many_questions()
    {
        var board = new QuestionBoard();
        var received = new List<Question>();
        board.Received += received.Add;
        var phone = IPAddress.Parse("192.168.1.20");
        Assert.Equal(AskResult.Closed, board.Ask("Why?", null, phone, Now));
        board.IsOpen = true;
        Assert.Equal(AskResult.Empty, board.Ask(" \n ", "Anna", phone, Now));
        Assert.Equal(AskResult.Received, board.Ask("Why\r\n is  {clock}\u202E?", " Anna ", phone, Now));
        Assert.Equal(new Question("Why is (clock) ?", "Anna", Now), Assert.Single(received));
        Assert.Equal(AskResult.TooFast, board.Ask("Again", null, phone, Now.AddSeconds(5)));
        Assert.Equal(AskResult.Received, board.Ask("Other phone", null, IPAddress.Parse("192.168.1.21"), Now.AddSeconds(5)));
        for (var i = 1; i < QuestionBoard.MaxPerHour; i++)
        {
            Assert.Equal(AskResult.Received, board.Ask(new string('x', 299) + "😀", null, phone, Now.AddMinutes(i)));
        }

        Assert.Equal(new string('x', 299), received[^1].Text);
        Assert.Equal(AskResult.TooFast, board.Ask("Too many", null, phone, Now.AddMinutes(30)));
        Assert.Equal(AskResult.Received, board.Ask("Next hour", null, phone, Now.AddMinutes(61)));
        board.SetWaiting(QuestionBoard.MaxWaiting);
        Assert.Equal(AskResult.TooFast, board.Ask("Full", null, IPAddress.Parse("192.168.1.22"), Now));
    }

    [Fact]
    public async Task Questions_come_in_over_the_lyrics_port_only()
    {
        var port = FakeAiServer.FreePort();
        var remote = FakeAiServer.FreePort();
        await using var server = new RemoteServer(_ => Task.CompletedTask);
        await server.StartAsync(port, remote, null);
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
        var ct = TestContext.Current.CancellationToken;
        Assert.Contains("Your question", await client.GetStringAsync("ask", ct), StringComparison.Ordinal);
        Assert.Contains("api/ask", await client.GetStringAsync("ask.js", ct), StringComparison.Ordinal);
        Assert.Contains("false", await client.GetStringAsync("api/ask", ct), StringComparison.Ordinal);

        // Without the header another site could send questions from a phone's browser.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("api/ask", new { text = "Why?" }, ct)).StatusCode);
        client.DefaultRequestHeaders.Add("X-Cantibeam", "1");
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("api/ask", new { text = "Why?" }, ct)).StatusCode);
        var board = new QuestionBoard { IsOpen = true };
        var received = new List<Question>();
        board.Received += received.Add;
        server.Questions = board;
        Assert.Contains("true", await client.GetStringAsync("api/ask", ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("api/ask", new { text = "" }, ct)).StatusCode);
        using var broken = new StringContent("{", System.Text.Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("api/ask", broken, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("api/ask", new { text = "Why?", name = "Anna" }, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync("api/ask", new { text = "Why?" }, ct)).StatusCode);
        Assert.Equal("Why?", Assert.Single(received).Text);
        using var other = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{remote}/") };
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("ask", ct)).StatusCode);
    }

    [Fact]
    public Task The_operator_shows_a_question() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var questions = h.Vm.Questions;
        await h.Vm.ShowQuestionsCommand.ExecuteAsync(null);
        Assert.Same(questions, h.Dialogs.QuestionsShown);
        Assert.False(questions.AddInvitationCommand.CanExecute(null));
        Assert.StartsWith("Phones cannot reach", questions.Status, StringComparison.Ordinal);

        var board = h.Composition.Get<NetworkServers>().Questions;
        questions.IsOpen = true;
        Assert.True(board.IsOpen);
        for (var i = 1; i <= 3; i++)
        {
            board.Ask($"Question {i}", i == 1 ? "Anna" : null, new IPAddress([10, 0, 0, (byte)i]), Now);
        }

        UI.Pump();
        Assert.Equal(3, questions.NewCount);
        Assert.Null(h.Vm.Live.Item);
        var window = new QuestionsWindow { DataContext = questions };
        window.Show();
        UI.Pump();
        Assert.Equal(3, Find.Named<ItemsControl>(window, "QuestionList").ItemCount);
        window.Close();

        questions.KeepCommand.Execute(questions.Rows[2]);
        questions.KeepCommand.Execute(questions.Rows[2]);
        Assert.Equal(["Question 3", "Question 2", "Question 1"], questions.Rows.Select(r => r.Text));
        questions.ShowCommand.Execute(questions.Rows[2]);
        Assert.Equal((2, true), (questions.NewCount, questions.HasNew));
        Assert.Equal(["Question 1"], h.Vm.Live.CurrentSlide!.Lines);
        Assert.Equal("Anna", h.Vm.Live.CurrentSlide.Heading);
        Assert.Empty(h.Vm.ScheduleItems);
        questions.RemoveShownCommand.Execute(null);
        questions.RemoveCommand.Execute(questions.Rows[0]);
        Assert.Single(questions.Rows);
        questions.RemoveAllCommand.Execute(null);
        Assert.False(questions.RemoveAllCommand.CanExecute(null));

        questions.Address = "http://192.168.1.10:8080/ask";
        questions.AddInvitationCommand.Execute(null);
        Assert.Equal("http://192.168.1.10:8080/ask", Assert.IsType<TextItem>(Assert.Single(h.Vm.ScheduleItems)).Link);
    });
}
