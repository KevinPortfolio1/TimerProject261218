public enum EventPhase
{
    Waiting,
    Warning,
    Active
}

public sealed record EventScheduleState(
    EventPhase Phase,
    DateTimeOffset CurrentWindowStart,
    DateTimeOffset NextTargetTime,
    TimeSpan RemainingToTarget,
    TimeSpan RemainingInCurrentPhase,
    string LocationHint);

public sealed class PeriodicTargetClock
{
    private readonly DateTimeOffset _anchorStartTime;
    private readonly string _locationHint;
    private readonly TimeSpan _activeDuration;
    private readonly TimeSpan _cooldownAfterEnd;
    private readonly TimeSpan _warningLeadTime;
    private readonly TimeSpan _fullCycle;
    private readonly DateTimeOffset? _earliestTargetTime;

    public PeriodicTargetClock(
        DateTimeOffset anchorStartTime,
        string locationHint,
        TimeSpan activeDuration,
        TimeSpan cooldownAfterEnd,
        TimeSpan warningLeadTime,
        DateTimeOffset? earliestTargetTime = null)
    {
        if (activeDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(activeDuration), "事件持續時間必須大於 0。");
        }

        if (cooldownAfterEnd < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(cooldownAfterEnd), "冷卻時間不可小於 0。");
        }

        if (warningLeadTime < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(warningLeadTime), "預告提前時間不可小於 0。");
        }

        _anchorStartTime = anchorStartTime;
        _locationHint = locationHint;
        _activeDuration = activeDuration;
        _cooldownAfterEnd = cooldownAfterEnd;
        _warningLeadTime = warningLeadTime;
        _fullCycle = activeDuration + cooldownAfterEnd;
        _earliestTargetTime = earliestTargetTime;
    }

    public EventScheduleState Evaluate(DateTimeOffset now)
    {
        long elapsedTicks = (now - _anchorStartTime).Ticks;
        long cycleTicks = _fullCycle.Ticks;

        long cycleIndex = elapsedTicks >= 0
            ? elapsedTicks / cycleTicks
            : -((-elapsedTicks + cycleTicks - 1) / cycleTicks);

        long offsetTicks = checked(cycleIndex * cycleTicks);
        DateTimeOffset cycleStart = _anchorStartTime + TimeSpan.FromTicks(offsetTicks);
        DateTimeOffset activeEnd = cycleStart + _activeDuration;
        DateTimeOffset warningStart = cycleStart - _warningLeadTime;

        if (now >= cycleStart && now < activeEnd)
        {
            DateTimeOffset nextTarget = AlignEarliestTarget(cycleStart + _fullCycle);
            return new EventScheduleState(
                EventPhase.Active,
                cycleStart,
                nextTarget,
                nextTarget - now,
                activeEnd - now,
                $"【進行中】{_locationHint}");
        }

        if (now >= warningStart && now < cycleStart)
        {
            DateTimeOffset target = AlignEarliestTarget(cycleStart);
            return new EventScheduleState(
                EventPhase.Warning,
                warningStart,
                target,
                target - now,
                cycleStart - now,
                $"【預告提示】即將出現在 {_locationHint}");
        }

        DateTimeOffset rawTargetStart = now < warningStart
            ? cycleStart
            : cycleStart + _fullCycle;

        DateTimeOffset nextTargetStart = AlignEarliestTarget(rawTargetStart);
        TimeSpan diffToTarget = nextTargetStart - now;

        return new EventScheduleState(
            EventPhase.Waiting,
            activeEnd,
            nextTargetStart,
            diffToTarget,
            diffToTarget,
            $"目標地點：{_locationHint}");
    }

    private DateTimeOffset AlignEarliestTarget(DateTimeOffset candidateTarget)
    {
        if (!_earliestTargetTime.HasValue || candidateTarget >= _earliestTargetTime.Value)
        {
            return candidateTarget;
        }

        long diffTicks = (_earliestTargetTime.Value - candidateTarget).Ticks;
        long cycleTicks = _fullCycle.Ticks;
        long steps = (diffTicks + cycleTicks - 1) / cycleTicks;
        return candidateTarget + TimeSpan.FromTicks(checked(steps * cycleTicks));
    }
}