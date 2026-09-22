// Polyfill for C# 9+ `record` types compiled against netstandard2.1.
// netstandard2.1 reference assemblies do not declare IsExternalInit; without this
// shim the compiler rejects the positional record SkeletonGenerateOptions on this TFM.
namespace System.Runtime.CompilerServices;

internal static class IsExternalInit
{
}
