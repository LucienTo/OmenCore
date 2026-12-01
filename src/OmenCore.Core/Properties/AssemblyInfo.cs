using System.Runtime.CompilerServices;

// Some hardware/service types are `internal`; the Core test project tests them directly.
[assembly: InternalsVisibleTo("OmenCore.Core.Tests")]
