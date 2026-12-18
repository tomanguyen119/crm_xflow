using FluentAssertions;
using XFlow.Crm.Core.Projects;

namespace XFlow.Crm.Tests.Core;

public class CriticalPathTests
{
    private static DateOnly D(int month, int day) => new(2026, month, day);

    [Fact]
    public void Fs_chain_across_a_weekend_is_fully_critical()
    {
        // Thu 17/12 – Fri 18/12, then Mon 21/12 – Tue 22/12: the weekend is not float
        var tasks = new[] { new ScheduleTask(1, D(12, 17), D(12, 18)), new ScheduleTask(2, D(12, 21), D(12, 22)), new ScheduleTask(3, D(12, 23), D(12, 23)) };
        var links = new[] { new ScheduleLink(1, 2), new ScheduleLink(2, 3) };
        var r = CriticalPath.Compute(tasks, links);
        r.CriticalTaskIds.Should().BeEquivalentTo(new long[] { 1, 2, 3 });
        r.TotalFloatDays.Values.Should().OnlyContain(f => f == 0);
        r.ProjectEnd.Should().Be(D(12, 23));
    }

    [Fact]
    public void Parallel_shorter_branch_has_float_in_working_days()
    {
        // A (Mon 14 – Fri 18, 5 wd) → C (Mon 21); B (Mon 14 – Tue 15, 2 wd) → C : B has 3 working days of float
        var tasks = new[] { new ScheduleTask(1, D(12, 14), D(12, 18)), new ScheduleTask(2, D(12, 14), D(12, 15)), new ScheduleTask(3, D(12, 21), D(12, 21)) };
        var links = new[] { new ScheduleLink(1, 3), new ScheduleLink(2, 3) };
        var r = CriticalPath.Compute(tasks, links);
        r.CriticalTaskIds.Should().BeEquivalentTo(new long[] { 1, 3 });
        r.TotalFloatDays[2].Should().Be(3);
    }

    [Fact]
    public void Successor_planned_too_early_is_pushed_by_the_forward_pass()
    {
        // successor planned to start before its predecessor ends → project end moves out
        var tasks = new[] { new ScheduleTask(1, D(12, 14), D(12, 16)), new ScheduleTask(2, D(12, 15), D(12, 15)) };
        var r = CriticalPath.Compute(tasks, new[] { new ScheduleLink(1, 2) });
        r.ProjectEnd.Should().Be(D(12, 17));
        r.CriticalTaskIds.Should().BeEquivalentTo(new long[] { 1, 2 });
    }

    [Fact]
    public void Start_to_start_with_lag_and_cycle_detection()
    {
        var tasks = new[] { new ScheduleTask(1, D(12, 14), D(12, 18)), new ScheduleTask(2, D(12, 16), D(12, 18)) };
        var r = CriticalPath.Compute(tasks, new[] { new ScheduleLink(1, 2, "SS", 2) });
        r.TotalFloatDays[2].Should().Be(0);
        CriticalPath.WouldCreateCycle(new[] { new ScheduleLink(1, 2) }, 2, 1).Should().BeTrue();
        CriticalPath.WouldCreateCycle(new[] { new ScheduleLink(1, 2) }, 1, 3).Should().BeFalse();
        FluentActions.Invoking(() => CriticalPath.Compute(tasks, new[] { new ScheduleLink(1, 2), new ScheduleLink(2, 1) })).Should().Throw<InvalidOperationException>();
    }
}
