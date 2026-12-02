using System;

namespace DDtop
{
    internal static class PetCommand
    {
        internal static readonly string[] Actions = { "wave", "run", "look", "pat", "idle" };
        internal static bool IsValid(string action, string target)
        {
            if (Array.IndexOf(Actions, action) < 0 || target == null || target.Length > 255 ||
                target.IndexOfAny(new char[] {'\r','\n','\0'}) >= 0) return false;
            if (action == "idle") return target.Length == 0;
            if (action == "wave") return target.Length == 0 || target == "cursor";
            if (action == "run") return target.Length == 0 || target == "left" || target == "right" || target == "cursor";
            return true;
        }
        internal static bool Parse(string line, out string action, out string target)
        {
            line = (line ?? "").Trim();
            int space = line.IndexOf(' ');
            action = (space < 0 ? line : line.Substring(0, space)).ToLowerInvariant();
            target = space < 0 ? "" : line.Substring(space + 1).Trim().Trim('"');
            return IsValid(action, target);
        }
    }
}
