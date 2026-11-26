using FluentAssertions;
using ProductionService.Domain.Entities;
using ProductionService.Domain.Services;
using Xunit;

namespace ProductionService.Tests.R13;

/// <summary>R13 — quy tắc 1–5 (module-productionservice.md §5) trên dòng thời gian thuần.</summary>
public class R13EquipmentTimelineTests
{
    private static readonly Guid Station = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 10, 5, 8, 0, 0, TimeSpan.Zero);

    private static TimelineChange Apply(List<EquipmentStateEvent> events, EquipmentState s, int minutes, Guid? msg = null, int minorSec = 120)
        => EquipmentTimeline.ApplyStateChange(events, Station, s, T0.AddMinutes(minutes), msg ?? Guid.NewGuid(), EquipmentEventSource.Auto, minorSec, T0);

    private static void AssertNoOverlap(IEnumerable<EquipmentStateEvent> events)
    {
        var ordered = events.OrderBy(e => e.StartedAtUtc).ToList();
        for (var i = 1; i < ordered.Count; i++)
            ordered[i - 1].EndedAtUtc.Should().Be(ordered[i].StartedAtUtc, "các event nối tiếp, không hở không chồng");
        ordered.Count(e => e.IsOpen).Should().BeLessThanOrEqualTo(1);
    }

    [Fact]
    public void NewState_ClosesOpenEvent_AndOpensNew_WithDefaultReason()
    {
        var events = new List<EquipmentStateEvent>();
        Apply(events, EquipmentState.Running, 0);
        Apply(events, EquipmentState.Down, 10);

        events.Should().HaveCount(2);
        events[0].EndedAtUtc.Should().Be(T0.AddMinutes(10));
        events[1].IsOpen.Should().BeTrue();
        events[1].LossReasonId.Should().Be(SystemLossReasons.Unassigned);
        events[0].LossReasonId.Should().BeNull("Running không cần lý do");
    }

    [Fact]
    public void DuplicateMessageId_CreatesOnlyOneEvent()
    {
        var events = new List<EquipmentStateEvent>();
        var msg = Guid.NewGuid();
        Apply(events, EquipmentState.Running, 0, msg);
        Apply(events, EquipmentState.Running, 0, msg).IsEmpty.Should().BeTrue();
        Apply(events, EquipmentState.Down, 5, msg).IsEmpty.Should().BeTrue("cùng SourceMessageId");
        events.Should().ContainSingle();
    }

    [Fact]
    public void LateMessage_InsertsInPlace_WithoutOverlap()
    {
        var events = new List<EquipmentStateEvent>();
        Apply(events, EquipmentState.Running, 0);
        Apply(events, EquipmentState.Idle, 30);
        Apply(events, EquipmentState.Down, 10);   // đến trễ: cắt Running [0,30)

        var ordered = events.OrderBy(e => e.StartedAtUtc).ToList();
        ordered.Select(e => e.State).Should().Equal(EquipmentState.Running, EquipmentState.Down, EquipmentState.Idle);
        ordered[1].EndedAtUtc.Should().Be(T0.AddMinutes(30), "event chèn kéo tới hết khoảng cũ");
        AssertNoOverlap(events);
    }

    [Fact]
    public void MessageBeforeFirstEvent_FillsGapUntilNext()
    {
        var events = new List<EquipmentStateEvent>();
        Apply(events, EquipmentState.Running, 10);
        Apply(events, EquipmentState.Idle, 0);
        AssertNoOverlap(events);
        events.OrderBy(e => e.StartedAtUtc).First().EndedAtUtc.Should().Be(T0.AddMinutes(10));
    }

    [Fact]
    public void SameInstant_ReplacesState()
    {
        var events = new List<EquipmentStateEvent>();
        Apply(events, EquipmentState.Running, 0);
        Apply(events, EquipmentState.Setup, 0);
        events.Should().ContainSingle().Which.State.Should().Be(EquipmentState.Setup);
    }

    [Fact]
    public void ShortDown_GetsMinorStop_LongDownStaysUnassigned()
    {
        var events = new List<EquipmentStateEvent>();
        Apply(events, EquipmentState.Down, 0);
        Apply(events, EquipmentState.Running, 1);      // 60 s < 120 s
        Apply(events, EquipmentState.Down, 10);
        Apply(events, EquipmentState.Running, 20);     // 600 s

        var downs = events.Where(e => e.State == EquipmentState.Down).OrderBy(e => e.StartedAtUtc).ToList();
        downs[0].LossReasonId.Should().Be(SystemLossReasons.MinorStop);
        downs[1].LossReasonId.Should().Be(SystemLossReasons.Unassigned);
    }

    [Fact]
    public void ShortDown_WithAssignedReason_IsNotOverridden()
    {
        var events = new List<EquipmentStateEvent>();
        Apply(events, EquipmentState.Down, 0);
        var assigned = Guid.NewGuid();
        events[0].LossReasonId = assigned;
        Apply(events, EquipmentState.Running, 1);
        events[0].LossReasonId.Should().Be(assigned);
    }

    [Fact]
    public void Offline_UsesOfflineReason()
    {
        var events = new List<EquipmentStateEvent>();
        Apply(events, EquipmentState.Offline, 0);
        events.Single().LossReasonId.Should().Be(SystemLossReasons.Offline);
    }

    [Fact]
    public void Split_InsideOnly()
    {
        var e = new EquipmentStateEvent { Id = Guid.NewGuid(), StationId = Station, State = EquipmentState.Down, StartedAtUtc = T0, EndedAtUtc = T0.AddMinutes(30), LossReasonId = SystemLossReasons.Unassigned };
        var second = EquipmentTimeline.Split(e, T0.AddMinutes(10), T0);
        e.EndedAtUtc.Should().Be(T0.AddMinutes(10));
        second.StartedAtUtc.Should().Be(T0.AddMinutes(10));
        second.EndedAtUtc.Should().Be(T0.AddMinutes(30));
        second.Source.Should().Be(EquipmentEventSource.Split);

        var act = () => EquipmentTimeline.Split(e, T0.AddMinutes(10), T0);
        act.Should().Throw<ProductionRuleException>().Where(x => x.Code == ProductionErrorCodes.SplitOutsideEvent);
    }

    [Theory]
    [InlineData(EquipmentState.Down, LossCategory.Breakdown, true)]
    [InlineData(EquipmentState.Idle, LossCategory.PlannedStop, true)]
    [InlineData(EquipmentState.Setup, LossCategory.SetupAdjustment, true)]
    [InlineData(EquipmentState.Setup, LossCategory.Breakdown, false)]
    [InlineData(EquipmentState.Down, LossCategory.ProductionReject, false)]
    [InlineData(EquipmentState.Running, LossCategory.Breakdown, false)]
    public void ReasonCategory_ByState(EquipmentState state, LossCategory category, bool allowed)
        => EquipmentTimeline.IsCategoryAllowed(state, category).Should().Be(allowed);

    [Fact]
    public void OverlapsAuto_DetectsIntersection()
    {
        var events = new[] { new EquipmentStateEvent { StartedAtUtc = T0, EndedAtUtc = T0.AddMinutes(10), Source = EquipmentEventSource.Auto } };
        EquipmentTimeline.OverlapsAuto(events, T0.AddMinutes(5), T0.AddMinutes(15)).Should().BeTrue();
        EquipmentTimeline.OverlapsAuto(events, T0.AddMinutes(10), T0.AddMinutes(15)).Should().BeFalse();
    }

    [Fact]
    public void OfflineTracker_OpensAfter60s_AndClearsOnReconnect()
    {
        var t = new OfflineTracker();
        t.Observe("M1", "Error", T0).Should().BeFalse();
        t.Observe("M2", "Reconnecting", T0).Should().BeFalse();
        t.Observe("M2", "Connected", T0.AddSeconds(30)).Should().BeTrue();

        t.DueOffline(T0.AddSeconds(59)).Should().BeEmpty();
        t.DueOffline(T0.AddSeconds(61)).Should().ContainSingle().Which.Should().Be(("M1", T0));
        t.DueOffline(T0.AddSeconds(120)).Should().BeEmpty("chỉ mở một lần");
    }

    [Fact]
    public void SystemReasonIds_MatchConfigServiceSeed()
    {
        SystemLossReasons.Unassigned.Should().Be(ConfigService.Domain.Services.LossReasonRules.DeterministicGuid("UNASSIGNED"));
        SystemLossReasons.Offline.Should().Be(ConfigService.Domain.Services.LossReasonRules.DeterministicGuid("OFFLINE"));
        SystemLossReasons.MinorStop.Should().Be(ConfigService.Domain.Services.LossReasonRules.DeterministicGuid("MINOR_STOP"));
    }

    [Fact]
    public void Finalization_AfterConfiguredHours()
    {
        var e = new EquipmentStateEvent { StartedAtUtc = T0, EndedAtUtc = T0.AddHours(1) };
        EquipmentTimeline.IsFinalized(e, T0.AddHours(48), 48).Should().BeFalse();
        EquipmentTimeline.IsFinalized(e, T0.AddHours(49), 48).Should().BeTrue();
        EquipmentTimeline.IsFinalized(new EquipmentStateEvent { StartedAtUtc = T0 }, T0.AddDays(10), 48).Should().BeFalse("event mở");
    }
}
