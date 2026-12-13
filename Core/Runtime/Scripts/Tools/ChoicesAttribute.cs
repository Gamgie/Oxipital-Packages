using System;

namespace Oxipital
{
    /// <summary>A float field that holds one of a few modes (0, 1, 2...): the console shows it as a list with these names
    /// (Oxipital Live reports it as an enum, found by attribute name). The field stays a float for Chataigne.</summary>
    [AttributeUsage(AttributeTargets.Field)]
    public class ChoicesAttribute : Attribute
    {
        public readonly string[] names;
        public ChoicesAttribute(params string[] names) { this.names = names; }
    }
}
