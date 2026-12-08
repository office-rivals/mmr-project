---
"api": minor
---

Return no rating for a player in placement: `mmr`, `mu` and `sigma` on league players and leaderboard entries are now nullable and stay null until the player has 10 matches in the season, as do a match's `ratingDelta` and the player's rating-history entries. Calls without `seasonId` now count placement per season.
