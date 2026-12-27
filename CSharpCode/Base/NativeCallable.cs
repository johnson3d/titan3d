using System;

namespace EngineNS
{
    /// <summary>Generate a TitanManaged entry for a static method declared in a *.native.cs file.</summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class NativeCallableAttribute : Attribute
    {
        public string Name { get; }
        public NativeCallableAttribute(string name = null) => Name = name;
    }
}
