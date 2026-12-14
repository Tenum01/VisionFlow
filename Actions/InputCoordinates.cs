using System.Drawing;
using VisionFlow.Capture;
using VisionFlow.Vision;

namespace VisionFlow.Actions;

internal static class InputCoordinates
{
    private static Point Base(Anchor anchor, MatchResult match, Point? registered) => anchor switch
    {
        Anchor.Center when match.ClientCenter is Point center => center,
        Anchor.TopLeft when match.ClientArea is Rectangle area => area.Location,
        Anchor.Client => Point.Empty,
        Anchor.RegisteredCenter when registered is Point point => point,
        _ => throw new InvalidOperationException("클릭 기준 좌표가 없습니다.")
    };

    public static Position FromScreen(Point screen, Anchor anchor, CaptureCoordinates coordinates,
        MatchResult match, Point? registered)
    {
        var client = coordinates.ScreenToClient(screen);
        EnsureInside(client, coordinates.ClientBounds.Size);
        var origin = Base(anchor, match, registered);
        return new(anchor, checked(client.X - origin.X), checked(client.Y - origin.Y));
    }

    public static Point Resolve(Position p, MatchResult match, Point? registered, Size client)
    {
        var origin = Base(p.Origin, match, registered);
        int x = checked(origin.X + p.X), y = checked(origin.Y + p.Y);
        if (p.RandomX < 0 || p.RandomY < 0) throw new ArgumentOutOfRangeException(nameof(p));
        EnsureInside(new(checked(x - p.RandomX), checked(y - p.RandomY)), client);
        EnsureInside(new(checked(x + p.RandomX), checked(y + p.RandomY)), client);
        return new(Random.Shared.Next(x - p.RandomX, x + p.RandomX + 1),
            Random.Shared.Next(y - p.RandomY, y + p.RandomY + 1));
    }

    public static void EnsureInside(Point point, Size size)
    {
        if (!new Rectangle(Point.Empty, size).Contains(point))
            throw new ArgumentOutOfRangeException(nameof(point), "입력 좌표가 대상 영역 밖입니다.");
    }
}
