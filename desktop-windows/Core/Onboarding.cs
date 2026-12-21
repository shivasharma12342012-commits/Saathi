namespace Saathi.Windows.Core;

public enum OnboardingStep
{
    Agent = 0,
    Share = 1,
    Permissions = 2,
    Voice = 3,
    Practice = 4
}

public sealed class OnboardingFlow
{
    public sealed record Facts(bool ConsentCovered, bool PermissionsGranted = false);

    public OnboardingStep Step { get; private set; }
    public HashSet<OnboardingStep> Seen { get; } = [];
    public bool Finished { get; private set; }

    public OnboardingFlow(OnboardingStep initial = OnboardingStep.Agent)
    {
        Step = initial;
        Seen.Add(initial);
    }

    public bool CanGoBack => Step != OnboardingStep.Agent && !Finished;
    public bool CanSkip => Step is OnboardingStep.Agent or OnboardingStep.Voice && !Finished;

    public bool CanContinue(Facts f) => !Finished && Step switch
    {
        OnboardingStep.Share => f.ConsentCovered,
        OnboardingStep.Practice => CanFinish(f),
        _ => true
    };

    public bool CanFinish(Facts f) =>
        f.ConsentCovered && Seen.Contains(OnboardingStep.Share) && Seen.Contains(OnboardingStep.Permissions);

    public bool Next(Facts f)
    {
        if (!CanContinue(f)) return false;
        if (Step == OnboardingStep.Practice) { Finished = true; return true; }
        var next = Step + 1;
        if (next > OnboardingStep.Share && !(f.ConsentCovered && Seen.Contains(OnboardingStep.Share)))
            return false;
        if (next == OnboardingStep.Permissions && f.PermissionsGranted)
        {
            Seen.Add(OnboardingStep.Permissions);
            next = OnboardingStep.Voice;
        }
        Step = next;
        Seen.Add(next);
        return true;
    }

    public bool Back()
    {
        if (!CanGoBack) return false;
        Step -= 1;
        Seen.Add(Step);
        return true;
    }

    public bool Skip(Facts f)
    {
        if (!CanSkip) return false;
        var target = Step == OnboardingStep.Agent ? OnboardingStep.Share : OnboardingStep.Practice;
        if (target > OnboardingStep.Share && !(f.ConsentCovered && Seen.Contains(OnboardingStep.Share)))
            return false;
        Step = target;
        Seen.Add(target);
        return true;
    }
}
