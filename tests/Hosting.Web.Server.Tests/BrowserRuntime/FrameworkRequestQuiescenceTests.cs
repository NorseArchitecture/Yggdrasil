using Microsoft.Playwright;
using Norse.Hosting.BrowserTesting;

namespace Norse.Hosting.Web.Server.Tests.BrowserRuntime;

public sealed class FrameworkRequestQuiescenceTests
{
	[Fact]
	async Task Framework_request_cannot_enter_between_the_final_decision_and_unsubscribe()
	{
		var origin = new Uri("http://127.0.0.1:54321");
		FrameworkRequestActivity activity = new(origin);
		var runtimeRequest = FrameworkRequest("/_framework/runtime.wasm");
		var runtimeResponse = Substitute.For<IResponse>();
		runtimeResponse.Ok.Returns(true);
		runtimeResponse.Url.Returns(new Uri(origin, "/_framework/runtime.wasm").AbsoluteUri);
		activity.Started(runtimeRequest).ShouldBeTrue();
		activity.Responded(runtimeResponse);
		activity.Finished(runtimeRequest);
		await Task.Delay(TimeSpan.FromMilliseconds(550), TestContext.Current.CancellationToken);
		var boundaryRequest = FrameworkRequest("/_framework/late.wasm");
		var acceptedDuringUnsubscribe = true;

		var completed = activity.TryComplete(() =>
			acceptedDuringUnsubscribe = activity.Started(boundaryRequest));

		completed.ShouldBeTrue();
		acceptedDuringUnsubscribe.ShouldBeFalse();
	}

	[Fact]
	async Task Cancellation_ends_navigation_without_waiting_for_the_Playwright_timeout()
	{
		var page = Substitute.For<IPage>();
		var navigation = new TaskCompletionSource<IResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
		page.GotoAsync("/", Arg.Any<PageGotoOptions>()).Returns(navigation.Task);
		page.CloseAsync(Arg.Any<PageCloseOptions>()).Returns(_ =>
		{
			navigation.TrySetException(new PlaywrightException("navigation aborted by page close"));
			return Task.FromException(new PlaywrightException("page close diagnostic"));
		});
		BrowserPhaseRunner runner = new(CancellationToken.None);

		var exception = await Should.ThrowAsync<BrowserFailure>(() => runner.RunAsync(
			"framework warm-up",
			TimeSpan.FromMilliseconds(50),
			cancellationToken => FrameworkRequestQuiescence.WaitAsync(
				page,
				new Uri("http://127.0.0.1:54321"),
				cancellationToken)));

		exception.Message.ShouldContain("Browser phase 'framework warm-up' timed out");
		await page.Received(1).CloseAsync(Arg.Any<PageCloseOptions>());
		navigation.Task.IsFaulted.ShouldBeTrue();
		exception.InnerException.ShouldBeAssignableTo<OperationCanceledException>();
		var cancellation = (OperationCanceledException)exception.InnerException!;
		var cleanupFailures = cancellation.Data[FrameworkRequestQuiescence.CleanupDiagnosticKey]
			.ShouldBeOfType<AggregateException>();
		cleanupFailures.InnerExceptions.Count.ShouldBe(2);
	}

	static IRequest FrameworkRequest(string path)
	{
		var request = Substitute.For<IRequest>();
		request.Url.Returns(new Uri(new Uri("http://127.0.0.1:54321"), path).AbsoluteUri);
		return request;
	}
}
