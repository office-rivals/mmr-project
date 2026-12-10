---
"api": minor
---

Return no rating for a player in placement: `mmr` on league players and leaderboard entries is now nullable and stays null until the player has 10 matches in the season, as does a match's `ratingDelta`, and the player's rating-history entries are left out until then (calls without `seasonId` count placement per season). `mu` and `sigma` are removed from league player, leaderboard entry and rating-history entry responses.
