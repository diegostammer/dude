namespace Dude.Sdk.Tests;

public class FailuresTests
{
    private static void Fail() => throw new InvalidOperationException("first");

    [Fact]
    [Feature("CONN-0121")]
    public async Task A_rethrown_exception_is_the_same_one_with_its_stack_trace()
    {
        var original = Should.Throw<InvalidOperationException>(Fail);
        var again = await Should.ThrowAsync<InvalidOperationException>(async () =>
        {
            try
            {
                Fail();
            }
            catch (InvalidOperationException e)
            {
                await Task.Yield();
                throw e.Rethrow();
            }
        });
        again.Message.ShouldBe("first");
        again.StackTrace!.ShouldContain(nameof(Fail));
        original.ShouldNotBeSameAs(again);
        Should.Throw<ArgumentNullException>(() => ((Exception)null!).Rethrow());
    }
}
