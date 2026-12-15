// The real Beijing road network: OSM segments from the aSTEP database, routed on the
// RoadGraph that PostgresRoadGraphLoader built from the same table.
//
// Why snap to a segment and not to a node:
// travel time exists per segment (intersection to intersection), and intersections can be
// hundreds of meters apart. So a pin is projected onto the nearest segment's geometry, and the
// route uses the part of that segment that is actually driven:
//
//   time = (1 - tOrigin) * originSegment.Weight          rest of the origin segment
//        + ShortestPath(originSegment.To, destSegment.From)
//        + tDest * destSegment.Weight                     first part of the destination segment
//
// where t is how far along the segment the pin lies (0 = start, 1 = end). This assumes
// a constant speed along a single segment.

using System.Runtime.InteropServices;
using Npgsql;
using TravelTime.PathFinding;

class OsmRoadNetwork : IRoadNetwork
{
    // Pins further than this from every road are rejected instead of snapped.
    const double MaxSnapDistanceMeters = 1000;

    // Twin segments of a two-way road share the same geometry. Anything within this
    // distance of the best match counts as the same spot, so both directions are tried.
    const double SameSpotToleranceMeters = 0.5;

    const double MetersPerDegreeLat = 111_320;

    readonly RoadGraph _graph;
    readonly OsmSegment[] _segments;
    readonly Dictionary<string, int> _indexById;
    readonly SpatialGrid _grid;

    /// <summary>One OSM edge: a one-way piece of road from intersection <c>From</c> to <c>To</c>.</summary>
    /// <param name="Lats">Latitudes of the shape points, in driving order.</param>
    /// <param name="Lons">Longitudes of the shape points, in driving order.</param>
    internal sealed record OsmSegment(Segment GraphSegment, string Name, double LengthMeters, double[] Lats, double[] Lons);

    /// <summary>Where a position lands on one segment.</summary>
    /// <param name="Fraction">How far along the segment, from 0 (start) to 1 (end).</param>
    readonly record struct SegmentHit(int Index, double Fraction, Coordinate Point, double DistanceMeters);

    internal OsmRoadNetwork(RoadGraph graph, OsmSegment[] segments)
    {
        _graph = graph;
        _segments = segments;
        _indexById = new Dictionary<string, int>(segments.Length);
        for (int i = 0; i < segments.Length; i++)
            _indexById[segments[i].GraphSegment.Id] = i;
        _grid = new SpatialGrid(segments);
    }

    // The full network is ~311,000 segments: far too much for the browser, and the
    // OpenStreetMap tiles already show the roads. So the map draws nothing extra.
    public IReadOnlyList<Road> Roads => [];

    /// <summary>
    /// Reads the geometry and names of every segment in <paramref name="graph"/>.
    /// The graph must already be loaded from the same database (by PostgresRoadGraphLoader).
    /// </summary>
    public static async Task<OsmRoadNetwork> LoadAsync(NpgsqlConnection connection, RoadGraph graph)
    {
        var graphSegments = graph.Segments.ToDictionary(s => s.Id);
        var segments = new List<OsmSegment>(graphSegments.Count);

        // Shape points as two arrays, in driving order (the geometry runs from u to v).
        const string query = """
            SELECT e.fid::text, e.name, e.highway, e.length,
                   ARRAY(SELECT ST_Y(d.geom) FROM ST_DumpPoints(e.geometry) d ORDER BY d.path),
                   ARRAY(SELECT ST_X(d.geom) FROM ST_DumpPoints(e.geometry) d ORDER BY d.path)
            FROM osm_edges e
            """;

        await using var command = new NpgsqlCommand(query, connection) { CommandTimeout = 300 };
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var id = reader.GetString(0);
            // Only segments the graph knows about can be routed on.
            if (!graphSegments.TryGetValue(id, out var graphSegment))
                continue;

            var lats = reader.GetFieldValue<double[]>(4);
            var lons = reader.GetFieldValue<double[]>(5);
            if (lats.Length < 2)
                throw new InvalidDataException($"Segment '{id}' has fewer than two shape points.");

            var name = RoadName(
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2));

            segments.Add(new OsmSegment(graphSegment, name, reader.GetDouble(3), lats, lons));
        }

        if (segments.Count != graphSegments.Count)
            throw new InvalidDataException(
                $"Only {segments.Count} of {graphSegments.Count} graph segments have geometry.");

        return new OsmRoadNetwork(graph, segments.ToArray());
    }

    public SnapResult? Snap(Coordinate position)
    {
        var hits = FindNearestSegments(position);
        if (hits.Count == 0)
            return null;

        var best = hits[0];
        var segment = _segments[best.Index];
        return new SnapResult(segment.GraphSegment.Id, segment.Name, best.Point, best.DistanceMeters);
    }

    public TravelEstimate? FindRoute(Coordinate origin, Coordinate destination, DateTime departureTime)
    {
        // departureTime is not used yet: the weights are static historical averages.
        // The ML model will later make the travel time depend on it.
        var originHits = FindNearestSegments(origin);
        var destinationHits = FindNearestSegments(destination);

        TravelEstimate? best = null;

        // At most 2 x 2 combinations: one per driving direction at each end.
        foreach (var from in originHits)
        foreach (var to in destinationHits)
        {
            var candidate = RouteBetween(from, to);
            if (candidate is not null && (best is null || candidate.TravelTimeSeconds < best.TravelTimeSeconds))
                best = candidate;
        }

        return best;
    }

    TravelEstimate? RouteBetween(SegmentHit from, SegmentHit to)
    {
        var start = _segments[from.Index];
        var end = _segments[to.Index];

        // Both pins on the same segment, destination further ahead: just drive along it.
        if (from.Index == to.Index && from.Fraction <= to.Fraction)
        {
            var part = to.Fraction - from.Fraction;
            return new TravelEstimate(
                Points: Slice(start, from.Fraction, to.Fraction),
                DistanceKm: part * start.LengthMeters / 1000,
                TravelTimeSeconds: part * start.GraphSegment.Weight,
                Segments: part > 0 ? [new RouteSegment(start.GraphSegment.Id, from.Fraction, to.Fraction)] : []);
        }

        var path = RoutePlanner.ShortestPath(_graph, start.GraphSegment.To, end.GraphSegment.From);
        if (path is null)
            return null;

        // Rest of the origin segment, every segment in between, then the start of the destination segment.
        var points = Slice(start, from.Fraction, 1);
        var meters = (1 - from.Fraction) * start.LengthMeters;
        var seconds = (1 - from.Fraction) * start.GraphSegment.Weight + path.TotalWeight;
        var segments = new List<RouteSegment>();
        if (from.Fraction < 1)
            segments.Add(new RouteSegment(start.GraphSegment.Id, from.Fraction, 1));

        foreach (var id in path.SegmentIds)
        {
            var segment = _segments[_indexById[id]];
            AppendSkippingFirst(points, Slice(segment, 0, 1));
            meters += segment.LengthMeters;
            segments.Add(new RouteSegment(id, 0, 1));
        }

        AppendSkippingFirst(points, Slice(end, 0, to.Fraction));
        meters += to.Fraction * end.LengthMeters;
        seconds += to.Fraction * end.GraphSegment.Weight;
        if (to.Fraction > 0)
            segments.Add(new RouteSegment(end.GraphSegment.Id, 0, to.Fraction));

        return new TravelEstimate(points, meters / 1000, seconds, segments);
    }

    // Consecutive pieces share their end point, so drop the duplicate.
    static void AppendSkippingFirst(List<Coordinate> points, List<Coordinate> next) =>
        points.AddRange(next.Skip(1));

    /// <summary>
    /// The nearest segment, plus any segment just as near (the other direction of a two-way road).
    /// Sorted by distance; empty when nothing is within <see cref="MaxSnapDistanceMeters"/>.
    /// </summary>
    List<SegmentHit> FindNearestSegments(Coordinate position)
    {
        var hits = new List<SegmentHit>();
        foreach (var index in _grid.Candidates(position, MaxSnapDistanceMeters))
        {
            var hit = Project(position, index);
            if (hit.DistanceMeters <= MaxSnapDistanceMeters)
                hits.Add(hit);
        }

        if (hits.Count == 0)
            return hits;

        var nearest = hits.Min(hit => hit.DistanceMeters);
        return hits
            .Where(hit => hit.DistanceMeters <= nearest + SameSpotToleranceMeters)
            .OrderBy(hit => hit.DistanceMeters)
            .ToList();
    }

    /// <summary>Projects <paramref name="position"/> onto every piece of one segment and keeps the closest.</summary>
    SegmentHit Project(Coordinate position, int index)
    {
        var segment = _segments[index];

        // Flat projection: at Beijing's latitude a degree of longitude is shorter than a
        // degree of latitude, so longitudes are scaled by cos(latitude). Fine at city scale.
        // Use the segment's own latitude, as Slice does, so both agree on the fraction.
        double longitudeScale = Math.Cos(segment.Lats[0] * Math.PI / 180);

        double bestDistance = double.MaxValue, bestAlong = 0, travelled = 0;
        Coordinate bestPoint = position;

        for (int i = 0; i < segment.Lats.Length - 1; i++)
        {
            double dx = (segment.Lons[i + 1] - segment.Lons[i]) * longitudeScale, dy = segment.Lats[i + 1] - segment.Lats[i];
            double px = (position.Lon - segment.Lons[i]) * longitudeScale, py = position.Lat - segment.Lats[i];
            double pieceLength = Math.Sqrt(dx * dx + dy * dy);

            // pieceFraction = how far along this piece the closest point lies (0 = start, 1 = end)
            double pieceFraction = pieceLength == 0 ? 0 : Math.Clamp((px * dx + py * dy) / (pieceLength * pieceLength), 0, 1);
            double ex = dx * pieceFraction - px, ey = dy * pieceFraction - py;
            double distance = Math.Sqrt(ex * ex + ey * ey) * MetersPerDegreeLat;

            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestAlong = travelled + pieceFraction * pieceLength;
                bestPoint = new Coordinate(
                    segment.Lats[i] + (segment.Lats[i + 1] - segment.Lats[i]) * pieceFraction,
                    segment.Lons[i] + (segment.Lons[i + 1] - segment.Lons[i]) * pieceFraction);
            }

            travelled += pieceLength;
        }

        double fraction = travelled == 0 ? 0 : bestAlong / travelled;
        return new SegmentHit(index, fraction, bestPoint, bestDistance);
    }

    /// <summary>The part of a segment's geometry between two fractions of its length.</summary>
    static List<Coordinate> Slice(OsmSegment s, double fromFraction, double toFraction)
    {
        double k = Math.Cos(s.Lats[0] * Math.PI / 180);
        var lengths = new double[s.Lats.Length - 1];
        for (int i = 0; i < lengths.Length; i++)
        {
            double dx = (s.Lons[i + 1] - s.Lons[i]) * k, dy = s.Lats[i + 1] - s.Lats[i];
            lengths[i] = Math.Sqrt(dx * dx + dy * dy);
        }

        double total = lengths.Sum();
        double from = fromFraction * total, to = toFraction * total;

        var points = new List<Coordinate> { PointAt(s, lengths, from) };
        double travelled = 0;
        for (int i = 0; i < lengths.Length - 1; i++)
        {
            travelled += lengths[i];
            // Keep the shape points strictly between the two cut points.
            if (travelled > from && travelled < to)
                points.Add(new Coordinate(s.Lats[i + 1], s.Lons[i + 1]));
        }
        points.Add(PointAt(s, lengths, to));
        return points;
    }

    /// <summary>The point a given (flat-projected) distance along a segment.</summary>
    static Coordinate PointAt(OsmSegment s, double[] lengths, double distance)
    {
        for (int i = 0; i < lengths.Length; i++)
        {
            if (distance <= lengths[i] || i == lengths.Length - 1)
            {
                double t = lengths[i] == 0 ? 0 : Math.Clamp(distance / lengths[i], 0, 1);
                return new Coordinate(
                    s.Lats[i] + (s.Lats[i + 1] - s.Lats[i]) * t,
                    s.Lons[i] + (s.Lons[i + 1] - s.Lons[i]) * t);
            }
            distance -= lengths[i];
        }
        return new Coordinate(s.Lats[^1], s.Lons[^1]);
    }

    /// <summary>
    /// A readable name. OSM merges roads into Python-style lists like "['A', 'B']", so take
    /// the first one; unnamed roads (most residential streets) get their road type instead.
    /// </summary>
    static string RoadName(string? name, string? highway)
    {
        static string First(string value) =>
            value.StartsWith('[') ? value.Trim('[', ']').Split(',')[0].Trim().Trim('\'', '"') : value;

        if (!string.IsNullOrWhiteSpace(name))
            return First(name);

        var type = string.IsNullOrWhiteSpace(highway) ? "road" : First(highway).Replace('_', ' ');
        return $"Unnamed {type} road";
    }

    /// <summary>
    /// Splits the map into cells so a snap only checks segments near the click,
    /// instead of all ~1.6 million road pieces.
    /// </summary>
    sealed class SpatialGrid
    {
        // About 550 m north-south and 430 m east-west in Beijing.
        const double CellDegrees = 0.005;

        readonly Dictionary<(int X, int Y), List<int>> _cells = new();

        public SpatialGrid(OsmSegment[] segments)
        {
            for (int index = 0; index < segments.Length; index++)
            {
                var s = segments[index];
                for (int i = 0; i < s.Lats.Length - 1; i++)
                {
                    // Every cell the piece's bounding box touches gets the segment.
                    var (x0, y0) = Cell(Math.Min(s.Lats[i], s.Lats[i + 1]), Math.Min(s.Lons[i], s.Lons[i + 1]));
                    var (x1, y1) = Cell(Math.Max(s.Lats[i], s.Lats[i + 1]), Math.Max(s.Lons[i], s.Lons[i + 1]));
                    for (int x = x0; x <= x1; x++)
                    for (int y = y0; y <= y1; y++)
                    {
                        ref var list = ref CollectionsMarshal.GetValueRefOrAddDefault(_cells, (x, y), out _);
                        list ??= [];
                        // Neighbouring pieces of a segment often share a cell: add it once.
                        if (list.Count == 0 || list[^1] != index)
                            list.Add(index);
                    }
                }
            }
        }

        static (int X, int Y) Cell(double lat, double lon) =>
            ((int)Math.Floor(lon / CellDegrees), (int)Math.Floor(lat / CellDegrees));

        /// <summary>Every segment with a piece in a cell within <paramref name="radiusMeters"/> of the position.</summary>
        public HashSet<int> Candidates(Coordinate position, double radiusMeters)
        {
            // A cell is narrowest east-west, so use that width to know how many rings to search.
            double cellMeters = CellDegrees * MetersPerDegreeLat * Math.Cos(position.Lat * Math.PI / 180);
            int rings = (int)Math.Ceiling(radiusMeters / cellMeters);

            var (cx, cy) = Cell(position.Lat, position.Lon);
            var found = new HashSet<int>();
            for (int x = cx - rings; x <= cx + rings; x++)
            for (int y = cy - rings; y <= cy + rings; y++)
            {
                if (_cells.TryGetValue((x, y), out var list))
                    found.UnionWith(list);
            }
            return found;
        }
    }
}
