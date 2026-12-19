using System.Text.Json;
using RadarCoverageMonitor.Core;

namespace RadarCoverageMonitor.Tests;

/// <summary>The Python service must reproduce the same numbers from the same file.</summary>
public class CoverageConsistencyTests
{
    private sealed record Vectors(FieldVector Field, int TotalCells, List<VectorCase> Cases);
    private sealed record FieldVector(int XMin, int XMax, int YMin, int YMax, int GridCm);
    private sealed record VectorCase(string Name, List<PlacementVector> Placements, int CoveredCells);
    private sealed record PlacementVector(double X, double Y, int Theta, int Radius);

    private static readonly Vectors Data = Load();

    private static Vectors Load()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "shared-test-data", "coverage-vectors.json");
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        return JsonSerializer.Deserialize<Vectors>(File.ReadAllText(path), options)!;
    }

    public static IEnumerable<object[]> CaseNames() => Data.Cases.Select(c => new object[] { c.Name });

    [Fact]
    public void VectorFieldMatchesTheDefaultField()
    {
        Assert.Equal(Field.Default, new Field(Data.Field.XMin, Data.Field.XMax, Data.Field.YMin, Data.Field.YMax, Data.Field.GridCm));
        Assert.Equal(Data.TotalCells, Field.Default.CellCount);
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void CoverageMatchesTheSharedVector(string name)
    {
        VectorCase vector = Data.Cases.Single(c => c.Name == name);

        CoverageResult result = CoverageCalculator.Compute(
            Field.Default, vector.Placements.Select(p => new Placement(p.X, p.Y, p.Theta, p.Radius)));

        Assert.Equal(vector.CoveredCells, result.CoveredCells);
    }
}
