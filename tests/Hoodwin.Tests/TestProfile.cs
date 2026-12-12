internal static class TestProfile
{
    internal static HoodwinProfile Create(string directory)
    {
        var profile = new HoodwinProfile(directory);
        Directory.CreateDirectory(profile.Recovery);
        return profile;
    }
}
