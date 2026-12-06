using System.Reflection;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace UltimateUpdater.Tests;

/// <summary>
/// The test framework of this assembly: plain xUnit, plus one step after the last test and before the run is
/// reported as finished, while the host process is certainly alive. The scratch root of <see cref="TestTempRun"/>
/// goes away here; waiting for the process exit or the disposal of the framework instead lost the race against
/// the runner ending the host, which left the folders behind.
/// </summary>
public sealed class TestRunFramework : XunitTestFramework
{
    public TestRunFramework(IMessageSink messageSink)
        : base(messageSink)
    {
    }

    protected override ITestFrameworkExecutor CreateExecutor(AssemblyName assemblyName) =>
        new Executor(assemblyName, SourceInformationProvider, DiagnosticMessageSink);

    private sealed class Executor : XunitTestFrameworkExecutor
    {
        public Executor(AssemblyName assemblyName, ISourceInformationProvider sourceInformationProvider, IMessageSink diagnosticMessageSink)
            : base(assemblyName, sourceInformationProvider, diagnosticMessageSink)
        {
        }

        protected override async void RunTestCases(IEnumerable<IXunitTestCase> testCases, IMessageSink executionMessageSink, ITestFrameworkExecutionOptions executionOptions)
        {
            using var runner = new Runner(TestAssembly, testCases, DiagnosticMessageSink, executionMessageSink, executionOptions);
            await runner.RunAsync();
        }
    }

    private sealed class Runner : XunitTestAssemblyRunner
    {
        public Runner(ITestAssembly testAssembly, IEnumerable<IXunitTestCase> testCases, IMessageSink diagnosticMessageSink, IMessageSink executionMessageSink, ITestFrameworkExecutionOptions executionOptions)
            : base(testAssembly, testCases, diagnosticMessageSink, executionMessageSink, executionOptions)
        {
        }

        protected override Task BeforeTestAssemblyFinishedAsync()
        {
            TestTempRun.DisposeShared();
            return base.BeforeTestAssemblyFinishedAsync();
        }
    }
}
