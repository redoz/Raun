namespace Raun.CodeFixes.Test;

internal static class ResourceSources
{
    internal const string Models = """
        using Raun;
        using System.Threading.Tasks;
        public sealed record Patient(string Id) : IResource<Patient>, IResourceAlternate<PatientRow>
        {
            public static ResourceKey KeyFor(Patient value) => new(value.Id);
            public static ResourceKey KeyFor(PatientRow value) => new(value.Id);
        }
        public sealed record PatientRow(string Id);
        public sealed record Slot(string Id) : IResource<Slot>
        {
            public static ResourceKey KeyFor(Slot value) => new(value.Id);
        }
        public sealed record Booking(string Id) : IResource<Booking>
        {
            public static ResourceKey KeyFor(Booking value) => new(value.Id);
        }
        public sealed class Reserved : UpdatedAttribute { }
        """;
}
