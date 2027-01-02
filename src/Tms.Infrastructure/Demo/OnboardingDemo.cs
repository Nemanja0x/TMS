using Microsoft.Extensions.DependencyInjection;
using Tms.Application;
using Tms.Domain;

namespace Tms.Infrastructure;

/// <summary>
/// Podaci izmišljenog terminala za funkciju: brzo postavljanje i obuka, samo zapisi o vežbama. Promet starog sistema se ne izmišlja:
/// izmišljeni terminal nema završenih utovara, pa poređenje ne bi imalo šta da pokaže.
/// </summary>
internal static class OnboardingDemo
{
    public static void Run(IServiceProvider sp, string language)
    {
        var store = sp.GetRequiredService<ITmsStore>(); var now = sp.GetRequiredService<Journal>().Now; var english = language == "en";
        void Trained(string key, string person, int daysAgo, int done, int hints, params string[] mistakes)
        {
            var e = Exercises.Get(key); var at = now.AddDays(-daysAgo); var steps = e.Steps.Select((x, i) => new TrainingStepResult { Key = x.Key, Done = i < done, DoneUtc = i < done ? at.AddMinutes(2 * i + 2) : null, HintUsed = i < hints }).ToList(); var score = Tms.Domain.Rules.TrainingScore.Of(steps.Count, Math.Min(done, steps.Count), hints, mistakes.Length);
            store.Add(new TrainingRun { Exercise = key, Person = person, StartedUtc = at, FinishedUtc = at.AddMinutes(14), Steps = steps, Mistakes = mistakes.ToList(), Score = score, Status = Tms.Domain.Rules.TrainingScore.Passed(steps.Count, Math.Min(done, steps.Count), score) ? TrainingStatus.Passed : TrainingStatus.Failed });
        }
        Trained(Exercises.Regular, english ? "Mia Harding" : "Milica Savić", 6, 6, 1); Trained("credit", english ? "Mia Harding" : "Milica Savić", 5, 5, 0, "limit"); Trained(Exercises.Regular, english ? "Owen Blake" : "Ognjen Lukić", 2, 4, 2);
    }
}
