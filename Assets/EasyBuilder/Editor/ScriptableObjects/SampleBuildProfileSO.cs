using UnityEngine;

namespace EasyBuilder
{
    [CreateAssetMenu(menuName = "Easy Builder/New Sample Profile")]
    public class SampleBuildProfileSO : BaseBuildProfileSO
    {
        public override void ApplyProfile()
        {
            // Call the base first: it records the current settings so they can be restored afterwards.
            base.ApplyProfile();

            // Register what you're about to change; RevertProfile puts it back exactly as it was. For example:
            // TrackAsset(myGameSettings);                            // a settings ScriptableObject
            // TrackFile("Assets/Plugins/Android/mainTemplate.gradle"); // a file that isn't loaded as an asset

            // Your logic goes here...
        }

        public override void RevertProfile()
        {
            // Undo changes you didn't track here...

            base.RevertProfile();
        }
    }
}
