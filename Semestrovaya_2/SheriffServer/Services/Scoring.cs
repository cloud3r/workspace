using Sheriff.Protocol;
using SheriffServer.Models;

namespace SheriffServer.Services;

public static class Scoring
{
    public static Score[] Rank(IReadOnlyList<Player> players)
    {
        // Непроданные карты в руке и конфискованные товары в итог не входят.
        var scores = players.Select((p, index) => new Score(
                index, p.Nickname, p.Coins, p.Stall.Sum(c => c.Value),
                p.Stall.Count(c => !c.IsContraband), p.Stall.Count(c => c.IsContraband), false))
            .OrderByDescending(s => s.Total)
            .ThenByDescending(s => s.LegalCount)
            .ThenByDescending(s => s.ContrabandCount)
            .ToArray();

        // При полном равенстве делим победу, не отдавая преимущество первому подключившемуся.
        var best = scores[0];
        for (int i = 0; i < scores.Length; i++)
        {
            var score = scores[i];
            if (score.Total != best.Total || score.LegalCount != best.LegalCount
                || score.ContrabandCount != best.ContrabandCount)
                break;

            scores[i] = score with { IsWinner = true };
        }
        return scores;
    }
}
