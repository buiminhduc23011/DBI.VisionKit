namespace DBI.VisionKit.Core;

public enum CaliperScoreType { Position, Size, Contrast, PositionRelative, SizeRelative, Straddle }

/// <summary>Piecewise mapping from a raw measurement to a normalized score.</summary>
public sealed record CaliperScoreRule(CaliperScoreType Type, double Cutoff, double X1, double X0, double Y1, double Y0)
{
    public void Validate(bool single, double expectedWidth)
    {
        if (!Enum.IsDefined(Type) || new[] { Cutoff, X1, X0, Y1, Y0 }.Any(v => !double.IsFinite(v)) ||
            Y1 is < 0 or > 1 || Y0 is < 0 or > 1 ||
            !((Cutoff <= X1 && X1 < X0) || (Cutoff >= X1 && X1 > X0)))
            throw new InvalidDataException("Invalid scoring function: use ordered cutoff, X1 and X0, with scores from 0 to 1.");
        if ((Type is CaliperScoreType.Size or CaliperScoreType.SizeRelative or CaliperScoreType.PositionRelative) && (single || expectedWidth <= 0))
            throw new InvalidDataException("Size and relative position scoring need an edge pair and a positive expected width.");
        if (Type == CaliperScoreType.Straddle && single)
            throw new InvalidDataException("Straddle scoring needs an edge pair.");
    }

    public double Map(double raw)
    {
        bool ascending = X1 < X0;
        if (ascending ? raw < Cutoff : raw > Cutoff) return 0;
        if (ascending ? raw <= X1 : raw >= X1) return Y1;
        if (ascending ? raw >= X0 : raw <= X0) return Y0;
        return Y1 + (Y0-Y1) * (raw-X1) / (X0-X1);
    }
}

public sealed record CaliperScoringSettings(CaliperScoreRule[] Rules, int MaximumResults = 10, double MinimumScore = 0)
{
    public void Validate(bool single, double expectedWidth)
    {
        if (Rules is not { Length: > 0 and <= 16 } || MaximumResults is < 1 or > 100 ||
            !double.IsFinite(MinimumScore) || MinimumScore is < 0 or > 1)
            throw new InvalidDataException("Choose 1 to 16 scoring methods, 1 to 100 results and a minimum score from 0 to 1.");
        foreach (var rule in Rules) { if (rule == null) throw new InvalidDataException("Scoring method cannot be null."); rule.Validate(single,expectedWidth); }
    }
}

public sealed record CaliperPatternCandidate(int FirstEdge, int SecondEdge, double Position, double Width, double Score, double[] ContributingScores)
{
    public string ScoreDetails => string.Join(", ",ContributingScores.Select(score => score.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)));
}
