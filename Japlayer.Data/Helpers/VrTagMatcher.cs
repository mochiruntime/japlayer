namespace Japlayer.Data.Helpers
{
    public static class VrTagMatcher
    {
        public const string VrTagName = "VR";

        public static bool IsVrTagged(IEnumerable<string>? userTags)
        {
            if (userTags == null)
            {
                return false;
            }

            foreach (var tag in userTags)
            {
                if (string.Equals(tag, VrTagName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
