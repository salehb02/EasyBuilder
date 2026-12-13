using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace EasyBuilder
{
    /// <summary>
    /// Your own action after each profile's build, for example to upload, copy or install the build. Implement it in a
    /// plain editor class; Easy Builder finds it on its own, in the window and on CI, and creates one instance per batch.
    /// It runs once Easy Builder is done with the profile: the build is on disk and the profile's changes are reverted.
    /// It also runs for a build that failed or was canceled, so check <see cref="BuildRunner.ProfileResult.Result"/>.
    /// If it throws, the profile counts as failed and the batch stops. A lower <c>callbackOrder</c> runs first.
    /// </summary>
    public interface IPostProfileBuild : IOrderedCallback
    {
        void OnPostProfileBuild(BuildRunner.ProfileResult result);
    }

    /// <summary>
    /// Your own action once after the whole batch, for example to send the builds and the changelog to your team.
    /// Implement it in a plain editor class; Easy Builder finds it on its own, in the window and on CI. It runs after
    /// the project settings are restored and the changelog is written (<see cref="BuildRunner.Request.WrittenChangelogPath"/>).
    /// <c>results</c> has the profiles that were built, in order: fewer than requested when the batch stopped early.
    /// If it throws, the error is logged and, on CI, Unity exits with code 1. A lower <c>callbackOrder</c> runs first.
    /// A class that implements both interfaces gets both calls on the same instance.
    /// </summary>
    public interface IPostBatchBuild : IOrderedCallback
    {
        void OnPostBatchBuild(BuildRunner.Request request, IReadOnlyList<BuildRunner.ProfileResult> results);
    }

    /// <summary>The project's <see cref="IPostProfileBuild"/> and <see cref="IPostBatchBuild"/> actions for one batch.</summary>
    internal sealed class PostBuildActions
    {
        private readonly List<IPostProfileBuild> _profileActions;
        private readonly List<IPostBatchBuild> _batchActions;

        /// <summary>True when an action threw, or couldn't be created.</summary>
        public bool Failed { get; private set; }

        private PostBuildActions(List<object> instances, bool failed)
        {
            _profileActions = Sort(instances.OfType<IPostProfileBuild>());
            _batchActions = Sort(instances.OfType<IPostBatchBuild>());
            Failed = failed;
        }

        /// <summary>Creates one instance of each action class, shared by both calls so it can collect every profile's result.</summary>
        public static PostBuildActions Load()
        {
            var instances = new List<object>();
            var failed = false;

            var types = TypeCache.GetTypesDerivedFrom<IPostProfileBuild>()
                .Concat(TypeCache.GetTypesDerivedFrom<IPostBatchBuild>())
                .Distinct()
                .Where(type => !type.IsAbstract && !type.IsInterface && !type.ContainsGenericParameters)
                .OrderBy(type => type.FullName, StringComparer.Ordinal);

            foreach (var type in types)
            {
                if (typeof(UnityEngine.Object).IsAssignableFrom(type))
                {
                    Debug.LogWarning($"[EasyBuilder] {type.FullName} is a Unity object, so it isn't run as a post-build action. Implement the interface in a plain class.");
                    continue;
                }

                try
                {
                    instances.Add(Activator.CreateInstance(type, nonPublic: true));
                }
                catch (MissingMethodException)
                {
                    failed = true;
                    Debug.LogError($"[EasyBuilder] The post-build action {type.FullName} needs a constructor without parameters, so it won't run.");
                }
                catch (Exception e)
                {
                    failed = true;
                    var cause = e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : e;
                    Debug.LogError($"[EasyBuilder] Couldn't create the post-build action {type.FullName}, so it won't run. {cause.GetType().Name}: {cause.Message}");
                }
            }

            return new PostBuildActions(instances, failed);
        }

        /// <summary>Runs every <see cref="IPostProfileBuild"/>. One that throws marks a successful build as failed; the others still run.</summary>
        public void RunAfterProfile(BuildRunner.ProfileResult result)
        {
            foreach (var action in _profileActions)
            {
                try
                {
                    action.OnPostProfileBuild(result);
                }
                catch (Exception e)
                {
                    Failed = true;
                    Debug.LogException(e);

                    // A failed or canceled build keeps its own error.
                    if (result.Result == BuildResult.Succeeded)
                    {
                        result.Result = BuildResult.Failed;
                        result.Error = $"Post-build action {action.GetType().Name} failed: {e.Message}";
                    }
                }
            }
        }

        /// <summary>Runs every <see cref="IPostBatchBuild"/>. One that throws is logged; the others still run.</summary>
        public void RunAfterBatch(BuildRunner.Request request, IReadOnlyList<BuildRunner.ProfileResult> results)
        {
            foreach (var action in _batchActions)
            {
                try
                {
                    action.OnPostBatchBuild(request, results);
                }
                catch (Exception e)
                {
                    Failed = true;
                    Debug.LogError($"[EasyBuilder] Post-build action {action.GetType().Name} failed: {e.Message}");
                    Debug.LogException(e);
                }
            }
        }

        private static List<T> Sort<T>(IEnumerable<T> actions) where T : IOrderedCallback =>
            actions.Select(action => (action, order: GetOrder(action))).OrderBy(entry => entry.order).Select(entry => entry.action).ToList();

        // OrderBy is stable, so actions with the same order keep the order of their class names.
        private static int GetOrder(IOrderedCallback action)
        {
            try
            {
                return action.callbackOrder;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return 0;
            }
        }
    }
}
