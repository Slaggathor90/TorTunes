using TorTunes.Core;

namespace TorTunes.Core.Tests;

public class BackgroundWorkTests
{
    [Fact]
    public void Run_returns_the_result_and_can_be_nested_and_repeated()
    {
        var sum = 0;
        for (int i = 0; i < 3; i++)
            sum += BackgroundWork.Run(() => BackgroundWork.Run(() => 2));
        Assert.Equal(6, sum);
    }

    [Fact]
    public void Scope_ends_even_when_the_work_throws()
    {
        Assert.Throws<InvalidOperationException>(() => BackgroundWork.Run(() => throw new InvalidOperationException()));
        Assert.Equal(7, BackgroundWork.Run(() => 7)); // the thread can enter background mode again
    }
}
