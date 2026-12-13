using System;

namespace Oxipital
{
    /// <summary>A float field the console shows and sets as a whole number (Oxipital Live reports it as an int, found by
    /// attribute name). The field stays a float, so Chataigne sessions and their ramps are unchanged.</summary>
    [AttributeUsage(AttributeTargets.Field)]
    public class WholeNumberAttribute : Attribute { }
}
