using System.Reflection;
using Xunit.Abstractions;
using Xunit.Sdk;

// Replaces xunit v2's test framework for this assembly only; see BoundedParallelTestFramework for why.
[assembly: Xunit.TestFramework("ShiftManager.Tests.Helpers.BoundedParallelTestFramework", "ShiftManager.Tests")]

namespace ShiftManager.Tests.Helpers;

/// <summary>
/// The xunit test framework for this assembly: the stock one, except that parallel test collections are
/// limited by a semaphore instead of by xunit's <c>MaxConcurrencySyncContext</c>.
///
/// **Why.** With <c>MaxParallelThreads = N</c> xunit installs a synchronization context whose work queue is
/// strictly first-in-first-out and has N worker threads, then posts the START of every test collection to it
/// (about 630 of them in this suite) before anything runs. A test that awaits real asynchronous work (an
/// <c>HttpClient</c> call into <c>TestServer</c>, <c>Task.Delay</c>, file I/O) resumes by posting its
/// continuation to that same queue, i.e. BEHIND every collection that has not started yet. The continuation
/// then waits for the remaining queue to drain, which is minutes into a full run. Measured on the full suite
/// with <c>MaxParallelThreads=8</c>: a test whose body is two <c>Task.Delay(30)</c> took 20 minutes, and six
/// <c>WebApplicationFactory</c> tests failed with "HttpClient.Timeout of 100 seconds elapsing" because the
/// continuation that reads the response body could not run before the timer fired. The failures were not a
/// shared database or any shared state; they were this scheduling.
///
/// **What this does.** It leaves xunit's synchronization context uninstalled, so continuations resume on the
/// thread pool at once, and it bounds the work with a <see cref="SemaphoreSlim"/> held for the whole life of a
/// collection. At most <c>MaxParallelThreads</c> collections are in flight, each runs its tests one after
/// another exactly as before, and a collection waiting for a slot costs no thread. Collections marked
/// <c>DisableParallelization</c> still run alone after the parallel ones (xunit's own logic), and
/// <c>xUnit.ParallelizeTestCollections=false</c> still serializes everything: this class only changes how the
/// parallel path is scheduled. No test, collection or fixture is changed.
///
/// **What N means now.** <c>xUnit.MaxParallelThreads=N</c> is the number of test COLLECTIONS in flight at once
/// (like xunit 2.8's "conservative" mode), no longer the number of worker threads. A collection whose test
/// awaits does not hold a thread while it waits, but it still holds its slot. ALWAYS pass an explicit value
/// (for example <c>-- xUnit.MaxParallelThreads=8</c>): with none, xunit's default is the processor count, and on
/// a 32-core machine a bare <c>dotnet test</c> would run 32 collections at once. A value of zero or less
/// means unlimited, as in xunit.
///
/// **Version note.** This relies on <c>XunitTestAssemblyRunner.SetupSyncContext</c>, a protected virtual of
/// xunit 2.x (the project pins 2.5.3). It is not part of xunit v3; drop this class when moving to v3. The test
/// <c>BoundedParallelTestFrameworkRegistrationTests</c> fails if a rename or move of this class silently
/// restores the stock framework.
/// </summary>
public sealed class BoundedParallelTestFramework : XunitTestFramework
{
    public BoundedParallelTestFramework(IMessageSink diagnosticMessageSink)
        : base(diagnosticMessageSink)
    {
    }

    protected override ITestFrameworkExecutor CreateExecutor(AssemblyName assemblyName)
        => new Executor(assemblyName, SourceInformationProvider, DiagnosticMessageSink);

    private sealed class Executor : XunitTestFrameworkExecutor
    {
        public Executor(AssemblyName assemblyName, ISourceInformationProvider sourceInformationProvider, IMessageSink diagnosticMessageSink)
            : base(assemblyName, sourceInformationProvider, diagnosticMessageSink)
        {
        }

        protected override async void RunTestCases(
            IEnumerable<IXunitTestCase> testCases,
            IMessageSink executionMessageSink,
            ITestFrameworkExecutionOptions executionOptions)
        {
            using var runner = new Runner(TestAssembly, testCases, DiagnosticMessageSink, executionMessageSink, executionOptions);
            await runner.RunAsync();
        }
    }

    private sealed class Runner : XunitTestAssemblyRunner
    {
        private SemaphoreSlim? _slots;

        public Runner(
            ITestAssembly testAssembly,
            IEnumerable<IXunitTestCase> testCases,
            IMessageSink diagnosticMessageSink,
            IMessageSink executionMessageSink,
            ITestFrameworkExecutionOptions executionOptions)
            : base(testAssembly, testCases, diagnosticMessageSink, executionMessageSink, executionOptions)
        {
        }

        // xunit calls this once, only on its parallel path, with the effective cap (the runner setting, the
        // assembly attribute, or the processor count). The stock implementation installs the FIFO sync context;
        // here it only sizes the semaphore. A cap of zero or less means "unlimited", as in xunit.
        protected override void SetupSyncContext(int maxParallelThreads)
            => _slots = new SemaphoreSlim(maxParallelThreads > 0 ? maxParallelThreads : int.MaxValue);

        protected override async Task<RunSummary> RunTestCollectionAsync(
            IMessageBus messageBus,
            ITestCollection testCollection,
            IEnumerable<IXunitTestCase> testCases,
            CancellationTokenSource cancellationTokenSource)
        {
            var slots = _slots;
            if (slots is null)
            {
                return await base.RunTestCollectionAsync(messageBus, testCollection, testCases, cancellationTokenSource);
            }

            try
            {
                await slots.WaitAsync(cancellationTokenSource.Token);
            }
            catch (OperationCanceledException)
            {
                // The run was cancelled (Ctrl+C, xUnit.StopOnFail) while this collection was still queued for a slot.
                // Stock xunit 2.5.3 does not catch OperationCanceledException here, so letting it escape could crash the
                // test host; a collection that never started contributes nothing, as in the stock runner.
                return new RunSummary();
            }

            // The slot is taken from here on, so it is released in finally and only then.
            try
            {
                return await base.RunTestCollectionAsync(messageBus, testCollection, testCases, cancellationTokenSource);
            }
            finally
            {
                slots.Release();
            }
        }

        public override void Dispose()
        {
            _slots?.Dispose();
            base.Dispose();
        }
    }
}
