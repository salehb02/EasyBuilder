using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace EasyBuilder
{
    /// <summary>
    /// What to leave out of a build: scripting defines, files, Android Gradle dependencies and manifest entries, or your
    /// own <see cref="StripStep"/> kinds. Assign it to build profiles (Strip Profiles, in their Build section); a profile
    /// can have several. After each build, the build file is checked for what the steps left out.
    /// </summary>
    [CreateAssetMenu(menuName = "Easy Builder/New Strip Profile", order = 1)]
    public class StripProfileSO : ScriptableObject
    {
        [SerializeReference] private List<StripStep> steps = new();

        [Tooltip("When the finished build still contains something a step left out, mark the build as failed (the batch stops). " +
                 "Off: the problems are only logged.")]
        [SerializeField] private bool failBuildWhenCheckFails = true;

        public IReadOnlyList<StripStep> Steps => steps;

        /// <summary>The steps that are on.</summary>
        public IEnumerable<StripStep> EnabledSteps => steps.Where(step => step != null && step.Enabled);

        public bool FailBuildWhenCheckFails => failBuildWhenCheckFails;

        /// <summary>Adds a step, for example from your own setup code.</summary>
        public void AddStep(StripStep step)
        {
            if (step != null)
                steps.Add(step);
        }

        /// <summary>The scripting defines the enabled steps add to the build.</summary>
        public string[] GetScriptingDefines() =>
            EnabledSteps.SelectMany(step => step.GetScriptingDefines()).Distinct().ToArray();

        public void Validate(BuildTarget target, List<string> errors)
        {
            for (var i = 0; i < steps.Count; i++)
            {
                var step = steps[i];

                if (step == null)
                {
                    errors.Add($"Step {i + 1}'s class can't be found (renamed or deleted). Remove the step or bring the class back.");
                    continue;
                }

                if (!step.Enabled)
                    continue;

                var stepErrors = new List<string>();
                step.Validate(target, stepErrors);
                errors.AddRange(stepErrors.Select(error => $"{step.Title}: {error}"));
            }
        }

        /// <summary>"3 steps · Defines: GOOGLE_PLAY".</summary>
        public string Describe()
        {
            var enabled = EnabledSteps.ToList();
            var text = enabled.Count == 0 ? "No steps" : string.Join(", ", enabled.Select(step => step.Title));
            var defines = GetScriptingDefines();
            return defines.Length > 0 ? $"{text}  ·  Defines: {string.Join(", ", defines)}" : text;
        }

        /// <summary>What these strip profiles would do if the project were built for the target now. Changes nothing.</summary>
        public static StripPreview Preview(IEnumerable<StripProfileSO> profiles, BuildTarget target)
        {
            var list = profiles.Where(profile => profile != null).Distinct().ToList();
            var preview = new StripPreview(target, list.SelectMany(profile => profile.GetScriptingDefines()).Distinct().ToList());

            foreach (var profile in list)
            {
                foreach (var step in profile.EnabledSteps)
                {
                    preview.Prefix = list.Count > 1 ? $"{profile.name} › {step.Title}" : step.Title;

                    try
                    {
                        step.Preview(preview);
                    }
                    catch (Exception e)
                    {
                        preview.Error($"Preview failed: {e.Message}");
                        Debug.LogException(e);
                    }
                }
            }

            preview.Prefix = null;
            return preview;
        }

        /// <summary>The checks the enabled steps of these strip profiles ask for.</summary>
        public static StripCheckList CollectChecks(IEnumerable<StripProfileSO> profiles, BuildTarget target)
        {
            var checks = new StripCheckList(target);

            foreach (var profile in profiles.Where(profile => profile != null).Distinct())
            {
                foreach (var step in profile.EnabledSteps)
                {
                    checks.Source = step.Title;

                    try
                    {
                        step.AddChecks(checks);
                    }
                    catch (Exception e)
                    {
                        checks.Add(new ErrorCheck($"couldn't list its checks: {e.Message}"));
                        Debug.LogException(e);
                    }
                }
            }

            checks.Source = null;
            return checks;
        }
    }
}
