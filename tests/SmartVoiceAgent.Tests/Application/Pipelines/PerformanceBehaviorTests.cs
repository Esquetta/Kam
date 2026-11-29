using Core.CrossCuttingConcerns.Logging.Serilog;
using FluentAssertions;
using Moq;
using Serilog;
using SmartVoiceAgent.Application.Behaviors.Performance;

namespace SmartVoiceAgent.Tests.Application.Pipelines;

public class PerformanceBehaviorTests
{
    // PerformanceBehavior warns above 500 ms.
    private const int SlowDelayMilliseconds = 550;

    [Fact]
    public async Task Handle_WhenHandlerIsSlowerThanThreshold_LogsWarning()
    {
        var logger = new Mock<ILogger>();
        var behavior = new PerformanceBehavior<TestCommand, string>(new TestLogger(logger.Object));

        var result = await behavior.Handle(
            new TestCommand(),
            async () =>
            {
                await Task.Delay(SlowDelayMilliseconds);
                return "done";
            },
            CancellationToken.None);

        result.Should().Be("done");
        logger.Verify(l => l.Warning(It.Is<string>(m => m.Contains("Performance Alert") && m.Contains(nameof(TestCommand)))), Times.Once);
        logger.Verify(l => l.Information(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenHandlerIsFast_LogsInformationOnly()
    {
        var logger = new Mock<ILogger>();
        var behavior = new PerformanceBehavior<TestCommand, string>(new TestLogger(logger.Object));

        var result = await behavior.Handle(new TestCommand(), () => Task.FromResult("done"), CancellationToken.None);

        result.Should().Be("done");
        logger.Verify(l => l.Information(It.Is<string>(m => m.Contains(nameof(TestCommand)))), Times.Once);
        logger.Verify(l => l.Warning(It.IsAny<string>()), Times.Never);
    }

    private sealed record TestCommand : ICommand<string>;

    private sealed class TestLogger(ILogger logger) : LoggerServiceBase(logger);
}
