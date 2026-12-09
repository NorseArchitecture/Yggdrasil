using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Norse.Hosting.BrowserTesting;

namespace Norse.Hosting.Stories.Tests.BrowserRuntime;

[Collection(StoriesBrowserCollection.Name)]
public sealed class StoriesBrowserRuntimeSmokeTests(StoriesBrowserFixture fixture)
{
	const string StorySelector = ".navigation-tree-item.type-story > .caption a.action";
	const string CatalogScenariosLink = "./?path=/custom/scenarios";
	const string ColdRegisterValidationLink = "./?path=/story/authentication-register--validation-errors";
	const string LoginLockedOutLink = "./?path=/story/authentication-login--locked-out";
	const string LoginNotAllowedLink = "./?path=/story/authentication-login--not-allowed";
	const string RegisterDefaultLink = "./?path=/story/authentication-register--default";
	const string HeldNavigationSelector = "[data-story-navigation]";
	const string PlaygroundEmail = "designer@example.com";
	const string PlaygroundPassword = "aaaaaaaa";
	const string CanvasMark = "register-default";
	static readonly TimeSpan
		_holdObservationWindow = TimeSpan.FromSeconds(10),
		_holdPollInterval = TimeSpan.FromMilliseconds(100);

	[Fact(Explicit = true, Timeout = 300_000)]
	[SuppressMessage("Design", "CA1031:Do not catch general exception types",
		Justification = "Stories-specific diagnostic append failures are secondary to the primary browser failure.")]
	async Task Released_catalog_renders_every_story_without_recursive_canvas_startup()
	{
		const string TestName = nameof(Released_catalog_renders_every_story_without_recursive_canvas_startup);
		var evidence = await fixture.OpenEvidenceAsync(TestName);
		StoriesRuntimeAudit? audit = null;
		try
		{
			await evidence.ExecuteAsync(async operation =>
			{
				var page = operation.Page;
				audit = new(page, fixture.Origin, () => fixture.CurrentState);
				try
				{
					fixture.CurrentState = "<cold register validation checkpoint>";
					RuntimeCheckpointEvidence coldEvidence = default;
					string coldValidationMessages = "<not observed>";
					await operation.RunPhaseAsync(
						"Cold direct Register validation checkpoint",
						BrowserTimeouts.HostStartup,
						async cancellationToken =>
						{
							await InstallLifecycleProbeAsync(page, cancellationToken);
							var checkpoint = audit.BeginCheckpoint();
							var frame = await OpenDirectStoryAsync(
								page,
								fixture.Origin,
								ColdRegisterValidationLink,
								cancellationToken);
							await AssertRequiredDriverCompleteAsync(page, frame, cancellationToken);
							coldValidationMessages = await AssertColdRegisterValidationAsync(
								page,
								frame,
								cancellationToken);
							await AssertFrameLawAsync(
								page,
								ColdRegisterValidationLink,
								audit,
								cancellationToken);
							coldEvidence = audit.AssertCheckpoint(
								checkpoint,
								"cold Register validation",
								RuntimeCheckpointLaw.ColdStartup);
						});

					fixture.CurrentState = "<catalog scenarios index>";
					await operation.RunPhaseAsync(
						"Stories catalog scenarios navigation",
						BrowserTimeouts.StoryState,
						async cancellationToken =>
						{
							await NavigateCatalogLinkAsync(page, CatalogScenariosLink, cancellationToken);
							await audit.CaptureFrameInventoryAsync(cancellationToken);
						});

					fixture.CurrentState = "<catalog disclosure expansion>";
					await operation.RunPhaseAsync(
						"Stories catalog root disclosure expansion",
						BrowserTimeouts.StoryState,
						cancellationToken => ExpandStoryRootsAsync(page, cancellationToken));

					fixture.CurrentState = "<catalog discovery>";
					DiscoveryResult discovery = default;
					await operation.RunPhaseAsync(
						"Stories catalog rendered-DOM discovery",
						BrowserTimeouts.StoryState,
						async cancellationToken =>
						{
							discovery = await DiscoverLinksAsync(page, cancellationToken);
							await audit.CaptureFrameInventoryAsync(cancellationToken);
						});

					fixture.CurrentState = "<pinned Login Locked Out re-entry checkpoint>";
					RuntimeCheckpointEvidence reentryEvidence = default;
					await operation.RunPhaseAsync(
						"Pinned Login Locked Out re-entry checkpoint",
						BrowserTimeouts.HostStartup,
						async cancellationToken =>
						{
							RequireDiscoveredLink(discovery, LoginLockedOutLink);
							RequireDiscoveredLink(discovery, LoginNotAllowedLink);
							var checkpoint = audit.BeginCheckpoint();
							List<string> checkpointDrivers = [];
							await DriveStoryAsync(
								page,
								LoginLockedOutLink,
								checkpointDrivers,
								audit,
								cancellationToken);
							await AssertStoryMessageAsync(
								page,
								LoginLockedOutLink,
								"This account is locked out. Try again later or reset your password.",
								cancellationToken);
							await DriveStoryAsync(
								page,
								LoginNotAllowedLink,
								checkpointDrivers,
								audit,
								cancellationToken);
							await DriveStoryAsync(
								page,
								LoginLockedOutLink,
								checkpointDrivers,
								audit,
								cancellationToken);
							await AssertStoryMessageAsync(
								page,
								LoginLockedOutLink,
								"This account is locked out. Try again later or reset your password.",
								cancellationToken);
							if (checkpointDrivers.Count != 3)
								throw new BrowserFailure(
									$"Pinned re-entry checkpoint completed {checkpointDrivers.Count} drivers; required 3.");
							reentryEvidence = audit.AssertCheckpoint(
								checkpoint,
								"pinned Login Locked Out re-entry",
								RuntimeCheckpointLaw.PinnedReentry);
						});

					List<string> drivenStates = [];
					var sweepCheckpoint = audit.BeginCheckpoint();
					foreach (var link in discovery.Links)
					{
						fixture.CurrentState = link;
						await operation.RunPhaseAsync(
							$"Stories catalog state {link}",
							BrowserTimeouts.StoryState,
							cancellationToken => DriveStoryAsync(
								page,
								link,
								drivenStates,
								audit,
								cancellationToken));
					}

					if (drivenStates.Count < 7)
						throw new BrowserFailure(
							$"Observed {drivenStates.Count} completed driver-backed states against required floor 7. " +
							$"Observed: {string.Join(", ", drivenStates)}");

					var sweepEvidence = audit.AssertCheckpoint(
						sweepCheckpoint,
						"full dynamic catalog sweep",
						RuntimeCheckpointLaw.FullSweep);
					Console.WriteLine(
						$"Cold Register checkpoint: messages={coldValidationMessages}; " +
						$"navigations={coldEvidence.NavigationCount}; bootstraps={coldEvidence.BootstrapCount}; " +
						$"lifecycle={coldEvidence.LifecycleEventCount}; routes={coldEvidence.Navigations}");
					Console.WriteLine(
						$"Pinned Login re-entry checkpoint: navigations={reentryEvidence.NavigationCount}; " +
						$"bootstraps={reentryEvidence.BootstrapCount}; lifecycle={reentryEvidence.LifecycleEventCount}; " +
						$"routes={reentryEvidence.Navigations}");
					Console.WriteLine(
						$"Rendered DOM discovery: selector={StorySelector}; total={discovery.Links.Length}; " +
						$"Authentication={discovery.AuthenticationCount}; Primitives={discovery.PrimitivesCount}; " +
						$"sample={discovery.DomSample}");
					Console.WriteLine(
						$"Catalog sweep: driven={drivenStates.Count}; max-live-frames={audit.MaxLiveFrameCount}; " +
						$"bootstrap-requests={audit.BootstrapCount}; " +
						$"checkpoint-navigations={sweepEvidence.NavigationCount}; " +
						$"checkpoint-lifecycle={sweepEvidence.LifecycleEventCount}");
				}
				catch
				{
					await audit.TryCaptureFrameInventoryAsync();
					throw;
				}
				finally
				{
					audit.Dispose();
				}
			}, StoriesBrowserFixture.CreateEvidencePolicy()).WaitAsync(TestContext.Current.CancellationToken);
		}
		catch (Exception exception)
		{
			if (audit is not null)
			{
				try
				{
					await audit.AppendFailureEvidenceAsync(TestName);
				}
				catch (Exception diagnosticFailure)
				{
					exception.Data["Stories detailed frame evidence"] = diagnosticFailure;
				}
			}
			throw;
		}
	}

	// Each playground Default whose success is a soft navigation. The destination is both where the frame
	// goes when nothing stops it and what the notice must name. Register has a second acceptable
	// observation: BlazingStory's fallback pushes /?path=/custom/scenarios straight after /.
	[Theory(Explicit = true, Timeout = 300_000)]
	[InlineData("register", RegisterDefaultLink, PlaygroundEmail, "/", "/?path=/custom/scenarios")]
	[InlineData("forgot-password", "./?path=/story/authentication-forgot-password--default", PlaygroundEmail,
		"/Account/ForgotPasswordConfirmation", null)]
	[InlineData("reset-password", "./?path=/story/authentication-reset-password--default", PlaygroundEmail,
		"/Account/ResetPasswordConfirmation", null)]
	[InlineData("rename-passkey", "./?path=/story/account-rename-passkey--default", "Home desktop",
		"/Account/Manage/Passkeys?status=passkey-updated", null)]
	async Task A_playground_success_navigation_is_held_in_its_canvas(
		string caseName,
		string link,
		string text,
		string destination,
		string? fallbackDestination)
	{
		await RunAuditedAsync(
			$"{nameof(A_playground_success_navigation_is_held_in_its_canvas)}_{caseName}",
			async (operation, audit) =>
			{
				var page = operation.Page;
				fixture.CurrentState = $"<playground {caseName}>";
				await operation.RunPhaseAsync(
					$"Playground {caseName} holds its success navigation",
					BrowserTimeouts.HostStartup,
					async cancellationToken =>
					{
						var frame = await OpenDirectStoryAsync(page, fixture.Origin, link, cancellationToken);
						await SubmitPlaygroundAsync(page, frame, text, cancellationToken);
						var held = await AwaitHeldNavigationAsync(
							page, frame, fixture.Origin, caseName, destination, fallbackDestination, cancellationToken);
						if (held != destination)
							throw new BrowserFailure(
								$"Case {caseName}: the notice named {held}; expected {destination}.");

						// A notice in the page is not a notice a reader sees. The canvas body cannot be scrolled and
						// most stories fill its height, so the whole notice must sit inside the visible canvas as
						// submitted. Nothing before this line scrolls the frame, so this is what the reader gets.
						await AwaitPlaywrightActionAsync(
							page,
							Assertions.Expect(frame.Locator(HeldNavigationSelector)).ToBeInViewportAsync(
								new() { Ratio = 1, Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
							cancellationToken);

						// The notice is catalog chrome: outside the story area, and wearing Bragi's scoped style,
						// which proves the RCL's style bundle reaches the canvas page.
						await AwaitPlaywrightActionAsync(
							page,
							Assertions.Expect(frame.Locator($".preview-story-area {HeldNavigationSelector}"))
								.ToHaveCountAsync(0, new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
							cancellationToken);
						await AwaitPlaywrightActionAsync(
							page,
							Assertions.Expect(frame.Locator(HeldNavigationSelector)).ToHaveCSSAsync(
								"border-top-style",
								"dashed",
								new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
							cancellationToken);
						await AwaitPlaywrightActionAsync(
							page,
							Assertions.Expect(frame.Locator(".preview-story-area form")).ToHaveCountAsync(
								1,
								new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
							cancellationToken);
						var storyId = StoryIdFrom(new(fixture.Origin, link), link);
						if (!IsStoryCanvasUrl(frame.Url, storyId))
							throw new BrowserFailure(
								$"Case {caseName}: the canvas is on {frame.Url}; required its story {storyId}.");
						await AssertFrameLawAsync(page, link, audit, cancellationToken);
					});
			},
			TestContext.Current.CancellationToken);
	}

	// The notice clears in the same iframe document, not merely in whichever canvas is visible next, and an
	// in-canvas link click is held like a form's success hop. A -> B -> A under the pinned re-entry law: no
	// new bootstrap, no beforeunload or pagehide.
	[Fact(Explicit = true, Timeout = 300_000)]
	async Task A_held_notice_clears_when_its_reused_canvas_moves_and_a_link_click_is_held()
	{
		await RunAuditedAsync(
			nameof(A_held_notice_clears_when_its_reused_canvas_moves_and_a_link_click_is_held),
			async (operation, audit) =>
			{
				var page = operation.Page;
				fixture.CurrentState = "<reused canvas: Register held>";
				IFrame? register = null;
				await operation.RunPhaseAsync(
					"Register holds its success navigation and its canvas is marked",
					BrowserTimeouts.HostStartup,
					async cancellationToken =>
					{
						await InstallLifecycleProbeAsync(page, cancellationToken);
						register = await OpenDirectStoryAsync(page, fixture.Origin, RegisterDefaultLink, cancellationToken);
						await SubmitPlaygroundAsync(page, register, PlaygroundEmail, cancellationToken);
						await AwaitHeldNavigationAsync(
							page, register, fixture.Origin, "reused-canvas-register", "/", "/?path=/custom/scenarios",
							cancellationToken);
						await MarkCanvasDocumentAsync(page, register, cancellationToken);
						await ExpandStoryRootsAsync(page, cancellationToken);
					});

				fixture.CurrentState = "<reused canvas: A to B to A>";
				await operation.RunPhaseAsync(
					"The notice clears across a move inside the same canvas document",
					BrowserTimeouts.HostStartup,
					async cancellationToken =>
					{
						var checkpoint = audit.BeginCheckpoint();
						await NavigateCatalogLinkAsync(page, ColdRegisterValidationLink, cancellationToken);
						var validation = await AwaitStoryFrameAsync(page, ColdRegisterValidationLink, cancellationToken);
						await AssertSameCanvasDocumentAsync(page, validation, ColdRegisterValidationLink, cancellationToken);
						await AssertNoHeldNoticeAsync(page, validation, cancellationToken);

						await NavigateCatalogLinkAsync(page, RegisterDefaultLink, cancellationToken);
						register = await AwaitStoryFrameAsync(page, RegisterDefaultLink, cancellationToken);
						await AssertSameCanvasDocumentAsync(page, register, RegisterDefaultLink, cancellationToken);
						await AssertNoHeldNoticeAsync(page, register, cancellationToken);
						await AwaitPlaywrightActionAsync(
							page,
							Assertions.Expect(register.Locator(".preview-story-area form")).ToHaveCountAsync(
								1,
								new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
							cancellationToken);
						audit.AssertCheckpoint(
							checkpoint,
							"notice clears in a reused canvas",
							RuntimeCheckpointLaw.PinnedReentry);
					});

				fixture.CurrentState = "<reused canvas: link click>";
				await operation.RunPhaseAsync(
					"An in-canvas link click is held and named",
					BrowserTimeouts.StoryState,
					async cancellationToken =>
					{
						var frame = register ?? throw new BrowserFailure("The Register canvas was never opened.");
						await AwaitPlaywrightActionAsync(
							page,
							frame.Locator(".preview-story-area a[href=\"Account/Login\"]").ClickAsync(
								new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
							cancellationToken);
						var held = await AwaitHeldNavigationAsync(
							page, frame, fixture.Origin, "reused-canvas-link", "/Account/Login", null, cancellationToken);
						if (held != "/Account/Login")
							throw new BrowserFailure($"The link notice named {held}; expected /Account/Login.");
						await AssertFrameLawAsync(page, RegisterDefaultLink, audit, cancellationToken);
					});
			},
			TestContext.Current.CancellationToken);
	}

	// The sweep's audit lifecycle, for an evidence run of its own. A failing body captures one last frame
	// inventory while the page is still open; the evidence run then flushes its screenshot, trace and logs;
	// and the audit's detailed inventory is appended to that run's frames.log.
	async Task RunAuditedAsync(
		string evidenceName,
		Func<BrowserEvidence.BrowserOperation, StoriesRuntimeAudit, Task> body,
		CancellationToken cancellationToken = default)
	{
		var evidence = await fixture.OpenEvidenceAsync(evidenceName);
		StoriesRuntimeAudit? audit = null;
		try
		{
			await evidence.ExecuteAsync(async operation =>
			{
				audit = new(operation.Page, fixture.Origin, () => fixture.CurrentState);
				try
				{
					await body(operation, audit);
				}
				catch
				{
					await audit.TryCaptureFrameInventoryAsync();
					throw;
				}
				finally
				{
					audit.Dispose();
				}
			}, StoriesBrowserFixture.CreateEvidencePolicy()).WaitAsync(cancellationToken);
		}
		catch (Exception exception)
		{
			if (audit is not null)
			{
				try
				{
					await audit.AppendFailureEvidenceAsync(evidenceName);
				}
				catch (Exception diagnosticFailure) when (diagnosticFailure is IOException or UnauthorizedAccessException)
				{
					exception.Data["Stories detailed frame evidence"] = diagnosticFailure;
				}
			}
			throw;
		}
	}

	static async Task InstallLifecycleProbeAsync(IPage page, CancellationToken cancellationToken)
	{
		var install = page.AddInitScriptAsync("""
			(() => {
				if (window.location.href === 'about:blank')
					return;
				for (const eventName of ['beforeunload', 'pagehide'])
					window.addEventListener(eventName, () =>
						console.info(`[NORSE-STORY-LIFECYCLE] frame=${window === window.top ? 'top' : 'child'} event=${eventName} url=${window.location.href}`));
			})();
			""");
		await AwaitPlaywrightActionAsync(page, install, cancellationToken);
	}

	// Navigates directly, then leaves the "is this circuit really up" proof to AwaitStoryFrameAsync
	// (the _blazing_story_ready_for_visible marker) and, immediately after this call returns, to
	// AssertRequiredDriverCompleteAsync -- a real JS-interop round trip through the connected SignalR
	// circuit.
	static async Task<IFrame> OpenDirectStoryAsync(
		IPage page,
		Uri origin,
		string link,
		CancellationToken cancellationToken)
	{
		var expectedUrl = new Uri(origin, link);
		await AwaitPlaywrightActionAsync(
			page,
			page.GotoAsync(expectedUrl.AbsoluteUri, new()
			{
				WaitUntil = WaitUntilState.DOMContentLoaded,
				Timeout = BrowserTimeouts.PlaywrightHostStartupMilliseconds,
			}),
			cancellationToken);
		await AwaitPlaywrightActionAsync(
			page,
			page.WaitForURLAsync(
				url => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
					uri.PathAndQuery == expectedUrl.PathAndQuery,
				new() { Timeout = BrowserTimeouts.PlaywrightHostStartupMilliseconds }),
			cancellationToken);
		return await AwaitStoryFrameAsync(page, link, cancellationToken);
	}

	static async Task NavigateCatalogLinkAsync(
		IPage page,
		string link,
		CancellationToken cancellationToken)
	{
		var target = page.Locator($"a[href=\"{EscapeCssAttribute(link)}\"]").First;
		await AwaitPlaywrightActionAsync(
			page,
			Assertions.Expect(target).ToBeVisibleAsync(
				new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
		var expectedUrl = new Uri(new Uri(page.Url), link);
		await AwaitPlaywrightActionAsync(
			page,
			target.ClickAsync(new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
		await AwaitPlaywrightActionAsync(
			page,
			page.WaitForURLAsync(
				url => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
					uri.PathAndQuery == expectedUrl.PathAndQuery,
				new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
	}

	static async Task AssertRequiredDriverCompleteAsync(
		IPage page,
		IFrame frame,
		CancellationToken cancellationToken)
	{
		var driver = frame.Locator("[data-norse-story-driver-state]");
		await AwaitPlaywrightActionAsync(
			page,
			Assertions.Expect(driver).ToHaveCountAsync(
				1,
				new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
		await AwaitPlaywrightActionAsync(
			page,
			Assertions.Expect(driver).ToHaveAttributeAsync(
				"data-norse-story-driver-state",
				"complete",
				new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
	}

	static async Task<string> AssertColdRegisterValidationAsync(
		IPage page,
		IFrame frame,
		CancellationToken cancellationToken)
	{
		var form = frame.Locator("form");
		string[] expectedMessages =
		[
			"'Password' must not be empty.",
			"The length of 'Password' must be at least 8 characters.",
		];
		foreach (var message in expectedMessages)
			await AwaitPlaywrightActionAsync(
				page,
				Assertions.Expect(form).ToContainTextAsync(
					message,
					new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
				cancellationToken);

		return await AwaitPlaywrightResultAsync(
			page,
			form.InnerTextAsync(new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
	}

	static void RequireDiscoveredLink(DiscoveryResult discovery, string requiredLink)
	{
		if (!discovery.Links.Contains(requiredLink, StringComparer.Ordinal))
			throw new BrowserFailure(
				$"Pinned checkpoint requires rendered link {requiredLink}. " +
				$"Observed: {string.Join(", ", discovery.Links)}");
	}

	static async Task AssertStoryMessageAsync(
		IPage page,
		string link,
		string expectedMessage,
		CancellationToken cancellationToken)
	{
		var frame = await AwaitStoryFrameAsync(page, link, cancellationToken);
		await AwaitPlaywrightActionAsync(
			page,
			Assertions.Expect(frame.Locator(".norse-model-errors")).ToContainTextAsync(
				expectedMessage,
				new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
	}

	static async Task<DiscoveryResult> DiscoverLinksAsync(
		IPage page,
		CancellationToken cancellationToken)
	{
		var stories = page.Locator(StorySelector);
		var links = await AwaitPlaywrightResultAsync(
			page,
			stories.EvaluateAllAsync<string[]>(
				"anchors => anchors.map(anchor => anchor.getAttribute('href')).filter(href => href !== null)"),
			cancellationToken);

		if (links.Length == 0)
		{
			var navigation = page.Locator(".navigation-tree");
			var navigationCount = await AwaitPlaywrightResultAsync(
				page,
				navigation.CountAsync(),
				cancellationToken);
			var renderedSubtree = navigationCount > 0 ?
				await AwaitPlaywrightResultAsync(
					page,
					navigation.First.EvaluateAsync<string>("element => element.outerHTML"),
					cancellationToken) :
				await AwaitPlaywrightResultAsync(
					page,
					page.Locator("body").EvaluateAsync<string>("element => element.innerHTML"),
					cancellationToken);
			throw new BrowserFailure(
				$"Rendered story discovery returned 0 states for selector {StorySelector}. " +
				$"Rendered navigation subtree: {renderedSubtree}");
		}

		var authenticationCount = links.Count(static path =>
			path.Contains("/story/authentication-", StringComparison.Ordinal));
		var primitivesCount = links.Count(static path =>
			path.Contains("/story/primitives-", StringComparison.Ordinal));
		if (links.Length < 20)
			throw new BrowserFailure(
				$"Rendered story discovery returned {links.Length} states against required floor 20. " +
				$"Observed href values: {string.Join(", ", links)}");
		if (authenticationCount == 0 || primitivesCount == 0)
			throw new BrowserFailure(
				$"Rendered story roots were incomplete: Authentication={authenticationCount}, " +
				$"Primitives={primitivesCount}. Observed href values: {string.Join(", ", links)}");

		var domSample = await AwaitPlaywrightResultAsync(
			page,
			stories.First.EvaluateAsync<string>(
				"anchor => anchor.closest('.navigation-tree-item')?.outerHTML ?? anchor.outerHTML"),
			cancellationToken);
		return new(links, authenticationCount, primitivesCount, domSample);
	}

	static async Task DriveStoryAsync(
		IPage page,
		string link,
		List<string> drivenStates,
		StoriesRuntimeAudit audit,
		CancellationToken cancellationToken)
	{
		var target = page.Locator($"a[href=\"{EscapeCssAttribute(link)}\"]");
		await ExpandDisclosuresUntilVisibleAsync(page, target, link, cancellationToken);
		await AwaitPlaywrightActionAsync(
			page,
			Assertions.Expect(target).ToBeVisibleAsync(
				new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
		var expectedUrl = new Uri(new Uri(page.Url), link);
		await AwaitPlaywrightActionAsync(
			page,
			target.ClickAsync(new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
		await AwaitPlaywrightActionAsync(
			page,
			page.WaitForURLAsync(
				url => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
					uri.PathAndQuery == expectedUrl.PathAndQuery &&
					uri.Fragment == expectedUrl.Fragment,
				new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);

		await audit.CaptureFrameInventoryAsync(cancellationToken);
		var frame = await AwaitStoryFrameAsync(page, link, cancellationToken);

		var driver = frame.Locator("[data-norse-story-driver-state]");
		var driverCount = await AwaitPlaywrightResultAsync(
			page,
			driver.CountAsync(),
			cancellationToken);
		if (driverCount > 0)
		{
			if (driverCount != 1)
				throw new BrowserFailure(
					$"State {link} rendered {driverCount} story-driver markers; required exactly 1.");
			drivenStates.Add(link);
			await AwaitPlaywrightActionAsync(
				page,
				Assertions.Expect(driver).ToHaveAttributeAsync(
					"data-norse-story-driver-state",
					"complete",
					new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
				cancellationToken);
		}

		await AssertFrameLawAsync(page, link, audit, cancellationToken);
	}

	static async Task<IFrame> AwaitStoryFrameAsync(
		IPage page,
		string link,
		CancellationToken cancellationToken)
	{
		var expectedUrl = new Uri(new Uri(page.Url), link);
		var storyId = StoryIdFrom(expectedUrl, link);
		var active = page.Locator(".canvas-container iframe");
		await AwaitPlaywrightActionAsync(
			page,
			Assertions.Expect(active).ToHaveCountAsync(
				1,
				new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
		var handle = await AwaitPlaywrightResultAsync(
			page,
			active.ElementHandleAsync(),
			cancellationToken) ?? throw new BrowserFailure($"No active iframe for {link}.");
		var frame = await AwaitPlaywrightResultAsync(
			page,
			handle.ContentFrameAsync(),
			cancellationToken) ?? throw new BrowserFailure($"No active frame for {link}.");
		await AwaitPlaywrightActionAsync(
			page,
			frame.WaitForURLAsync(
				url => IsStoryCanvasUrl(url, storyId),
				new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
		await AwaitPlaywrightActionAsync(
			page,
			Assertions.Expect(frame.Locator("body")).ToHaveAttributeAsync(
				"data-bs-parent-frame",
				"story",
				new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
		// BlazingStoryApp's own JS adds this class to the canvas document's <html> once fonts/styles
		// finish loading and frame-size adjustment settles: the definitive "canvas really rendered" signal.
		await AwaitPlaywrightActionAsync(
			page,
			Assertions.Expect(frame.Locator("html._blazing_story_ready_for_visible")).ToHaveCountAsync(
				1,
				new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
		// ".preview-story-area" is BlazingStory's own generic wrapper around a rendered story's content,
		// populated for every story type (a fake-driven form and a markup-only primitive alike): the
		// "canvas has real content" signal.
		await AwaitPlaywrightActionAsync(
			page,
			Assertions.Expect(frame.Locator(".preview-story-area > *")).Not.ToHaveCountAsync(
				0,
				new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
		return frame;
	}

	static async Task ExpandDisclosuresUntilVisibleAsync(
		IPage page,
		ILocator target,
		string link,
		CancellationToken cancellationToken)
	{
		// IsVisibleAsync is an immediate probe; Playwright 1.61 marks its Timeout option obsolete
		// and ignored. The surrounding 15-second phase token remains the terminal budget.
		if (await AwaitPlaywrightResultAsync(
			page,
			target.IsVisibleAsync(),
			cancellationToken))
			return;

		throw new BrowserFailure(
			$"Rendered story link {link} remained hidden after the audited root expand-all phase.");
	}

	static async Task ExpandStoryRootsAsync(IPage page, CancellationToken cancellationToken)
	{
		var expandAll = page.Locator(
			$".navigation-tree-item.type-container:has({StorySelector}) > .caption " +
			"button.sub-heading-action:has(use[href='#icon--expandall']):visible");
		while (await AwaitPlaywrightResultAsync(
			page,
			expandAll.CountAsync(),
			cancellationToken) > 0)
		{
			var disclosure = expandAll.First;
			await AwaitPlaywrightActionAsync(
				page,
				Assertions.Expect(disclosure).ToBeVisibleAsync(
					new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
				cancellationToken);
			await AwaitPlaywrightActionAsync(
				page,
				disclosure.ClickAsync(new()
				{
					Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds,
				}),
				cancellationToken);
		}
	}

	static async Task AssertFrameLawAsync(
		IPage page,
		string link,
		StoriesRuntimeAudit audit,
		CancellationToken cancellationToken)
	{
		await audit.CaptureFrameInventoryAsync(cancellationToken);
		var frames = page.Frames.ToArray();
		if (frames.Length > 7)
			throw new BrowserFailure(
				$"State {link} exposed {frames.Length} live frames; preview.91 permits at most 7.");

		var canvases = frames.Where(frame => !ReferenceEquals(frame, page.MainFrame)).ToArray();
		if (canvases.Length == 0)
			throw new BrowserFailure($"State {link} exposed no live canvas frames.");

		foreach (var frame in canvases)
		{
			if (!Uri.TryCreate(frame.Url, UriKind.Absolute, out var frameUri) ||
				frameUri.AbsolutePath != "/iframe.html")
				throw new BrowserFailure(
					$"State {link} exposed canvas URL {frame.Url}; required absolute path /iframe.html.");

			var body = frame.Locator("body");
			await AwaitPlaywrightActionAsync(
				page,
				Assertions.Expect(body).ToHaveAttributeAsync(
					"data-bs-parent-frame",
					new Regex("^(story|docs)$"),
					new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
				cancellationToken);
			var marker = await AwaitPlaywrightResultAsync(
				page,
				body.GetAttributeAsync(
					"data-bs-parent-frame",
					new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
				cancellationToken);
			if (marker is not ("story" or "docs"))
				throw new BrowserFailure(
					$"State {link} exposed canvas marker {marker ?? "<none>"}; required story or docs.");
			if (frame.ChildFrames.Count != 0)
				throw new BrowserFailure(
					$"State {link} exposed {frame.ChildFrames.Count} descendant frame(s) beneath {frame.Url}.");

			await AwaitPlaywrightActionAsync(
				page,
				Assertions.Expect(frame.Locator(".navigation-tree, .sidebar .explorer-menu")).ToHaveCountAsync(
					0,
					new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
				cancellationToken);
			await AwaitPlaywrightActionAsync(
				page,
				Assertions.Expect(frame.Locator("#blazor-error-ui")).ToBeHiddenAsync(
					new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
				cancellationToken);
			await AwaitPlaywrightActionAsync(
				page,
				Assertions.Expect(frame.Locator("#blazor-error-ui .reload")).ToBeHiddenAsync(
					new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
				cancellationToken);
		}
	}

	// Waits for the form to accept a submit (a statically rendered form offers none: Disabled="!CanSubmit"),
	// fills its first text input and every password field, and submits.
	static async Task SubmitPlaygroundAsync(
		IPage page,
		IFrame frame,
		string text,
		CancellationToken cancellationToken = default)
	{
		var story = frame.Locator(".preview-story-area");
		var submit = story.Locator("form :is(button, fluent-button)[type=submit]:not([disabled])").First;
		await AwaitPlaywrightActionAsync(
			page,
			Assertions.Expect(submit).ToBeVisibleAsync(
				new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
		await AwaitPlaywrightActionAsync(
			page,
			story.Locator("form input:not([type=password]):not([type=hidden]):visible").First.FillAsync(
				text,
				new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
		var passwords = story.Locator("form input[type=password]");
		var passwordCount = await AwaitPlaywrightResultAsync(page, passwords.CountAsync(), cancellationToken);
		for (var index = 0; index < passwordCount; index++)
			await AwaitPlaywrightActionAsync(
				page,
				passwords.Nth(index).FillAsync(
					PlaygroundPassword,
					new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
				cancellationToken);
		await AwaitPlaywrightActionAsync(
			page,
			submit.ClickAsync(new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
	}

	// The canvas page is this host's /iframe.html: origin and path both. Another origin's /iframe.html is a
	// departure like any other.
	static bool IsCanvasPage(Uri origin, Uri location) =>
		SameUri(location, origin, UriComponents.Scheme | UriComponents.HostAndPort) &&
		location.AbsolutePath == "/iframe.html";

	static bool SameUri(Uri left, Uri right, UriComponents components) =>
		Uri.Compare(left, right, components, UriFormat.Unescaped, StringComparison.Ordinal) == 0;

	// Three outcomes, never merged. The notice: returns what it names. The frame leaving the canvas page:
	// fails, saying whether it went where this case goes when nothing stops it. Neither within the window:
	// inconclusive -- a timeout cannot tell a submit that never dispatched from a guard that blocked without
	// rendering its notice, so the failure carries what the canvas rendered.
	//
	// A departure is expected only when the whole destination matches: the destinations are resolved against
	// the host's own origin and compared on scheme, host, effective port, path and query. The expected path
	// on another origin is an unexpected destination.
	static async Task<string> AwaitHeldNavigationAsync(
		IPage page,
		IFrame frame,
		Uri origin,
		string caseName,
		string destination,
		string? fallbackDestination,
		CancellationToken cancellationToken = default)
	{
		const UriComponents WholeDestination =
			UriComponents.Scheme | UriComponents.HostAndPort | UriComponents.PathAndQuery;
		Uri expected = new(origin, destination);
		Uri? fallback = fallbackDestination is null ?
			null :
			new(origin, fallbackDestination);
		var notice = frame.Locator(HeldNavigationSelector);
		var window = Stopwatch.StartNew();
		while (window.Elapsed < _holdObservationWindow)
		{
			if (!Uri.TryCreate(frame.Url, UriKind.Absolute, out var location) || !IsCanvasPage(origin, location))
			{
				var isExpected = location is not null &&
					(SameUri(location, expected, WholeDestination) ||
						(fallback is not null && SameUri(location, fallback, WholeDestination)));
				throw new BrowserFailure(isExpected ?
					$"Case {caseName}: the canvas left its story for its expected destination {frame.Url}." :
					$"Case {caseName}: the canvas left its story for an unexpected destination {frame.Url}; expected {expected.AbsoluteUri}.");
			}

			if (await AwaitPlaywrightResultAsync(page, notice.CountAsync(), cancellationToken) > 0)
				return await AwaitPlaywrightResultAsync(
					page,
					notice.First.GetAttributeAsync(
						"data-story-navigation",
						new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
					cancellationToken) ?? "<no value>";

			await Task.Delay(_holdPollInterval, cancellationToken);
		}

		var story = frame.Locator(".preview-story-area");
		var rendered = await AwaitPlaywrightResultAsync(
			page,
			story.InnerTextAsync(new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);
		var fields = await AwaitPlaywrightResultAsync(
			page,
			story.Locator("form input:not([type=password]):not([type=hidden])").EvaluateAllAsync<string[]>(
				"inputs => inputs.map(input => `${input.type}=${input.value}`)"),
			cancellationToken);
		throw new BrowserFailure(
			$"""
			Case {caseName}: inconclusive -- the submit produced neither a notice nor a navigation within {_holdObservationWindow.TotalSeconds:F0}s.
			Rendered story: {rendered}
			Fields: {string.Join(", ", fields)}
			""");
	}

	static async Task MarkCanvasDocumentAsync(
		IPage page,
		IFrame frame,
		CancellationToken cancellationToken = default) =>
		await AwaitPlaywrightActionAsync(
			page,
			frame.EvaluateAsync($"() => {{ window.__norseCanvasMark = '{CanvasMark}'; }}"),
			cancellationToken);

	// A different iframe with no notice proves nothing about clearing: the mark must have survived the move.
	static async Task AssertSameCanvasDocumentAsync(
		IPage page,
		IFrame frame,
		string state,
		CancellationToken cancellationToken = default)
	{
		var mark = await AwaitPlaywrightResultAsync(
			page,
			frame.EvaluateAsync<string?>("() => window.__norseCanvasMark ?? null"),
			cancellationToken);
		if (mark != CanvasMark)
			throw new BrowserFailure(
				$"State {state}: canvas not reused -- the active canvas document carries mark {mark ?? "<none>"}.");
	}

	static async Task AssertNoHeldNoticeAsync(
		IPage page,
		IFrame frame,
		CancellationToken cancellationToken = default) =>
		await AwaitPlaywrightActionAsync(
			page,
			Assertions.Expect(frame.Locator(HeldNavigationSelector)).ToHaveCountAsync(
				0,
				new() { Timeout = BrowserTimeouts.PlaywrightStoryStateMilliseconds }),
			cancellationToken);

	static string EscapeCssAttribute(string value) =>
		value.Replace("\\", "\\\\", StringComparison.Ordinal)
			.Replace("\"", "\\\"", StringComparison.Ordinal);

	static string StoryIdFrom(Uri expectedUrl, string link)
	{
		const string StoryPathPrefix = "?path=/story/";
		var decodedQuery = Uri.UnescapeDataString(expectedUrl.Query);
		if (!decodedQuery.StartsWith(StoryPathPrefix, StringComparison.Ordinal) ||
			decodedQuery.Length == StoryPathPrefix.Length)
			throw new BrowserFailure($"Rendered story href {link} did not expose the required /story/{{id}} path.");

		return decodedQuery[StoryPathPrefix.Length..];
	}

	static bool IsStoryCanvasUrl(string url, string storyId)
	{
		if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.AbsolutePath != "/iframe.html")
			return false;

		return uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
			.Any(part => part.Equals($"id={storyId}", StringComparison.Ordinal));
	}

	static async Task<T> AwaitPlaywrightResultAsync<T>(
		IPage page,
		Task<T> action,
		CancellationToken cancellationToken)
	{
		await AwaitPlaywrightActionAsync(page, action, cancellationToken);
		return await action;
	}

	[SuppressMessage("Design", "CA1031:Do not catch general exception types",
		Justification = "Page-close and action failures are diagnostics on the primary cancellation.")]
	static async Task AwaitPlaywrightActionAsync(
		IPage page,
		Task action,
		CancellationToken cancellationToken)
	{
		try
		{
			await action.WaitAsync(cancellationToken);
		}
		catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
		{
			List<Exception> cleanupFailures = [];
			try
			{
				await page.CloseAsync(new() { RunBeforeUnload = false });
			}
			catch (Exception cleanupFailure)
			{
				cleanupFailures.Add(cleanupFailure);
			}

			try
			{
				await action;
			}
			catch (Exception cleanupFailure)
			{
				cleanupFailures.Add(cleanupFailure);
			}

			if (cleanupFailures.Count > 0)
				exception.Data["Stories Playwright action cancellation cleanup"] = new AggregateException(
					"Stories Playwright action cancellation cleanup failed.",
					cleanupFailures);
			throw;
		}
	}

	readonly record struct DiscoveryResult(
		string[] Links,
		int AuthenticationCount,
		int PrimitivesCount,
		string DomSample);
}

public sealed class StoriesBrowserEvidencePolicyTests
{
	[Fact]
	void Cold_checkpoint_requires_exactly_one_outer_and_one_canvas_bootstrap()
	{
		RuntimeCheckpointPolicy.Assert(
			"cold",
			RuntimeCheckpointLaw.ColdStartup,
			[OuterBootstrap(), CanvasBootstrap()],
			[]);

		Should.Throw<BrowserFailure>(() => RuntimeCheckpointPolicy.Assert(
			"cold",
			RuntimeCheckpointLaw.ColdStartup,
			[OuterBootstrap()],
			[]));
		Should.Throw<BrowserFailure>(() => RuntimeCheckpointPolicy.Assert(
			"cold",
			RuntimeCheckpointLaw.ColdStartup,
			[OuterBootstrap(), CanvasBootstrap(), CanvasBootstrap()],
			[]));
		Should.Throw<BrowserFailure>(() => RuntimeCheckpointPolicy.Assert(
			"cold",
			RuntimeCheckpointLaw.ColdStartup,
			[OuterBootstrap(), NestedBootstrap()],
			[]));
	}

	[Fact]
	void Cold_checkpoint_requires_zero_lifecycle_events()
	{
		var bootstraps = new[] { OuterBootstrap(), CanvasBootstrap() };
		var initialPagehide = new RuntimeLifecycleObservation(
			"cold",
			"pagehide",
			"about:blank",
			true);

		RuntimeCheckpointPolicy.Assert(
			"cold",
			RuntimeCheckpointLaw.ColdStartup,
			bootstraps,
			[]);
		Should.Throw<BrowserFailure>(() => RuntimeCheckpointPolicy.Assert(
			"cold",
			RuntimeCheckpointLaw.ColdStartup,
			bootstraps,
			[initialPagehide]));
		Should.Throw<BrowserFailure>(() => RuntimeCheckpointPolicy.Assert(
			"cold",
			RuntimeCheckpointLaw.ColdStartup,
			bootstraps,
			[initialPagehide with { IsTopFrame = false }]));
	}

	[Fact]
	void Lifecycle_probe_payload_preserves_top_and_child_frame_provenance()
	{
		RuntimeLifecycleObservation.TryParse(
			"cold",
			"[NORSE-STORY-LIFECYCLE] frame=top event=pagehide url=about:blank",
			out var top).ShouldBeTrue();
		top.ShouldNotBeNull();
		top.IsTopFrame.ShouldBeTrue();
		top.EventName.ShouldBe("pagehide");
		top.Url.ShouldBe("about:blank");

		RuntimeLifecycleObservation.TryParse(
			"cold",
			"[NORSE-STORY-LIFECYCLE] frame=child event=beforeunload url=http://127.0.0.1:54321/iframe.html",
			out var child).ShouldBeTrue();
		child.ShouldNotBeNull();
		child.IsTopFrame.ShouldBeFalse();
		RuntimeLifecycleObservation.TryParse(
			"cold",
			"[NORSE-STORY-LIFECYCLE] event=pagehide url=about:blank",
			out _).ShouldBeFalse();
	}

	[Fact]
	void Pinned_reentry_requires_zero_bootstraps_and_zero_lifecycle_events()
	{
		RuntimeCheckpointPolicy.Assert(
			"re-entry",
			RuntimeCheckpointLaw.PinnedReentry,
			[],
			[]);

		Should.Throw<BrowserFailure>(() => RuntimeCheckpointPolicy.Assert(
			"re-entry",
			RuntimeCheckpointLaw.PinnedReentry,
			[CanvasBootstrap()],
			[]));
		Should.Throw<BrowserFailure>(() => RuntimeCheckpointPolicy.Assert(
			"re-entry",
			RuntimeCheckpointLaw.PinnedReentry,
			[],
			[new("re-entry", "pagehide", "about:blank", true)]));
	}

	[Fact]
	void Full_sweep_allows_legitimate_canvas_bootstraps_but_no_lifecycle_or_nested_catalog()
	{
		RuntimeCheckpointPolicy.Assert(
			"sweep",
			RuntimeCheckpointLaw.FullSweep,
			[CanvasBootstrap()],
			[]);

		Should.Throw<BrowserFailure>(() => RuntimeCheckpointPolicy.Assert(
			"sweep",
			RuntimeCheckpointLaw.FullSweep,
			[NestedBootstrap()],
			[]));
		Should.Throw<BrowserFailure>(() => RuntimeCheckpointPolicy.Assert(
			"sweep",
			RuntimeCheckpointLaw.FullSweep,
			[],
			[new("sweep", "pagehide", "about:blank", true)]));
	}

	static RuntimeBootstrapObservation OuterBootstrap() =>
		new("cold", "http://127.0.0.1:54321/_framework/blazor.web.js", "http://127.0.0.1:54321/", true);

	static RuntimeBootstrapObservation CanvasBootstrap() =>
		new("story", "http://127.0.0.1:54321/_framework/blazor.web.js", "http://127.0.0.1:54321/iframe.html?id=story", false);

	static RuntimeBootstrapObservation NestedBootstrap() =>
		new("story", "http://127.0.0.1:54321/_framework/blazor.web.js", "http://127.0.0.1:54321/", false);
}
