namespace EasyBuilder
{
    /// <summary>
    /// An example of a custom profile (see Custom profiles in the README). Not in the Create menu: it changes nothing the
    /// base profile doesn't. It stays so profiles made with its former New Sample Profile menu item still load.
    /// </summary>
    public class SampleBuildProfileSO : BaseBuildProfileSO
    {
        public override void ApplyProfile()
        {
            // Call the base first: it records the current settings so they can be restored afterwards.
            base.ApplyProfile();

            // Assets you change and save, and Unity's Android Gradle templates and manifests, are put back after the
            // build automatically. Register anything else you're about to change; RevertProfile puts it back exactly
            // as it was. For example:
            // TrackAsset(myGameSettings);                     // an asset you change without saving it
            // TrackFile("Assets/StreamingAssets/config.json"); // a file you write yourself

            // Your logic goes here...
        }

        public override void RevertProfile()
        {
            // Undo changes you didn't track here...

            base.RevertProfile();
        }
    }
}
