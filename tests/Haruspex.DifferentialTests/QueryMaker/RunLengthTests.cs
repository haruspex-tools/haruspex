namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>How many batches a run makes, by number and by time.</summary>
public class RunLengthTests
{
    [Fact]
    public void A_run_told_nothing_makes_one_batch()
    {
        var length = RunLength.From(batches: null, minutes: null);

        Assert.True(length.Another(done: 0, TimeSpan.Zero));
        Assert.False(length.Another(done: 1, TimeSpan.Zero));
    }

    [Fact]
    public void A_run_given_only_a_time_makes_batches_until_it_is_over()
    {
        var length = RunLength.From(batches: null, minutes: 5);

        Assert.True(length.Another(done: 40, TimeSpan.FromMinutes(4.9)));
        Assert.False(length.Another(done: 1, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void A_run_given_a_number_and_a_time_ends_at_whichever_comes_first()
    {
        var length = RunLength.From(batches: 2, minutes: 5);

        Assert.False(length.Another(done: 2, TimeSpan.FromMinutes(1)));
        Assert.False(length.Another(done: 1, TimeSpan.FromMinutes(6)));
    }

    [Fact]
    public void A_batch_has_what_is_left_of_the_run_and_never_more_than_its_own_limit()
    {
        var length = RunLength.From(batches: null, minutes: 20);

        Assert.Equal(TimeSpan.FromMinutes(15), length.Left(TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromMinutes(3), length.Left(TimeSpan.FromMinutes(17)));
        Assert.Equal(TimeSpan.Zero, length.Left(TimeSpan.FromMinutes(21)));
        Assert.Equal(TimeSpan.FromMinutes(15), RunLength.From(batches: 9, minutes: null).Left(TimeSpan.FromHours(2)));
    }
}
