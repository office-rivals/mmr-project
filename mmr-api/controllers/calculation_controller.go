package controllers

import (
	"fmt"
	"log/slog"
	"mmr/backend/mmr"
	view "mmr/backend/models"
	"net/http"

	"github.com/gin-gonic/gin"
	"github.com/intinig/go-openskill/types"
)

type CalculationController struct{}

// SubmitMMRCalculation godoc
//
//	@Summary		Submit an MMR calculation request
//	@Description	Submit two teams' details for MMR calculation
//	@Tags 			Calculation
//	@Accept			json
//	@Produce		json
//	@Param			request	body		view.MMRCalculationRequest	true	"MMR Calculation Request"
//	@Success		200		{object}	view.MMRCalculationResponse	"MMR calculation result"
//	@Router			/v1/mmr-calculation [post]
func (m CalculationController) SubmitMMRCalculation(c *gin.Context) {
	var req view.MMRCalculationRequest
	err := c.ShouldBindJSON(&req)

	if err != nil {
		c.AbortWithStatusJSON(http.StatusBadRequest, gin.H{"error": err.Error()})
		return
	}

	team1, team2, inputs, err := m.calculateMatch(req, nil)
	if err != nil {
		c.AbortWithStatusJSON(http.StatusBadRequest, gin.H{"error": err.Error()})
		return
	}
	response := m.GenerateResponse(req, team1, team2)

	slog.LogAttrs(c.Request.Context(), slog.LevelInfo, "mmr calculation", calculationLogAttrs(req, inputs, response)...)

	c.JSON(http.StatusOK, response)
}

// SubmitMMRCalculationsBatch godoc
//
//	@Summary		Submit multiple MMR calculation requests
//	@Description	Submit multiple MMR calculation requests
//	@Tags 			Calculation
//	@Accept			json
//	@Produce		json
//	@Param			request	body		[]view.MMRCalculationRequest	true	"MMR Calculation Requests"
//	@Success		200		{object}	[]view.MMRCalculationResponse	"MMR calculation results"
//	@Router			/v1/mmr-calculation/batch [post]
func (m CalculationController) SubmitMMRCalculationsBatch(c *gin.Context) {
	var req []view.MMRCalculationRequest
	err := c.ShouldBindJSON(&req)

	if err != nil {
		c.AbortWithStatusJSON(http.StatusBadRequest, gin.H{"error": err.Error()})
		return
	}

	responses := make([]view.MMRCalculationResponse, len(req))
	playerMap := make(PlayerMMRResultMap)
	for i, r := range req {
		team1, team2, inputs, err := m.calculateMatch(r, playerMap)
		if err != nil {
			c.AbortWithStatusJSON(http.StatusBadRequest, gin.H{"error": err.Error(), "batchIndex": i})
			return
		}
		response := m.GenerateResponse(r, team1, team2)
		responses[i] = response

		slog.LogAttrs(c.Request.Context(), slog.LevelInfo, "mmr calculation",
			append([]slog.Attr{slog.Int("batch.index", i)}, calculationLogAttrs(r, inputs, response)...)...,
		)

		for _, player := range team1.Players {
			playerMap[player.Id] = player.Player
		}
		for _, player := range team2.Players {
			playerMap[player.Id] = player.Player
		}
	}

	// Respond with the updated team data
	c.JSON(http.StatusOK, responses)
}

// playerInput is the rating a player's calculation actually started from: the
// requested rating, the soft-reset default for a previous-season rating, or,
// in a batch, the rating carried forward from the player's earlier match.
type playerInput struct {
	rating  types.Rating
	carried bool
}

// calculationLogAttrs records every input and output of one calculation as
// flat, scalar attributes so each value is its own queryable field once
// exported. Players are numbered from 1 in request order, team 1 first, which
// is the order the caller assigned their ids in. The MMR change is measured
// from the starting rating, so a season soft reset does not count as one.
func calculationLogAttrs(req view.MMRCalculationRequest, inputs []playerInput, response view.MMRCalculationResponse) []slog.Attr {
	requested := append(append([]view.MMRCalculationPlayerRating{}, req.Team1.Players...), req.Team2.Players...)
	results := append(append([]view.PlayerMMRResult{}, response.Team1.Players...), response.Team2.Players...)

	attrs := []slog.Attr{
		slog.Int("team1.score", *req.Team1.Score),
		slog.Int("team2.score", *req.Team2.Score),
		slog.Int("players", len(requested)),
	}

	maxChange := 0
	for i, in := range requested {
		prefix := fmt.Sprintf("player.%d.", i+1)
		team := 1
		if i >= len(req.Team1.Players) {
			team = 2
		}
		start := inputs[i]
		out := results[i]
		startMMR := int(mmr.RankingDisplayValue(start.rating.Mu, start.rating.Sigma))
		change := out.MMR - startMMR
		maxChange = max(maxChange, change, -change)

		attrs = append(attrs, slog.Int64(prefix+"id", in.Id), slog.Int(prefix+"team", team))
		if in.Mu != nil {
			attrs = append(attrs, slog.Float64(prefix+"mu_in", *in.Mu))
		}
		if in.Sigma != nil {
			attrs = append(attrs, slog.Float64(prefix+"sigma_in", *in.Sigma))
		}
		attrs = append(attrs,
			slog.Bool(prefix+"prev_season", in.IsPreviousSeasonRating != nil && *in.IsPreviousSeasonRating),
			slog.Bool(prefix+"carried", start.carried),
			slog.Float64(prefix+"mu_eff", start.rating.Mu),
			slog.Float64(prefix+"sigma_eff", start.rating.Sigma),
			slog.Int(prefix+"mmr_eff", startMMR),
			slog.Float64(prefix+"mu_out", out.Mu),
			slog.Float64(prefix+"sigma_out", out.Sigma),
			slog.Int(prefix+"mmr_out", out.MMR),
			slog.Int(prefix+"mmr_change", change),
		)
	}

	return append(attrs, slog.Int("max_abs_mmr_change", maxChange))
}

func startingRatings(playerMap PlayerMMRResultMap, teams ...mmr.TeamV2) []playerInput {
	var inputs []playerInput
	for _, team := range teams {
		for _, player := range team.Players {
			_, carried := playerMap[player.Id]
			inputs = append(inputs, playerInput{rating: player.Player, carried: carried})
		}
	}
	return inputs
}

func (m CalculationController) GenerateResponse(r view.MMRCalculationRequest, team1 mmr.TeamV2, team2 mmr.TeamV2) view.MMRCalculationResponse {
	response := view.MMRCalculationResponse{
		Team1: m.createTeamResult(*r.Team1.Score, team1),
		Team2: m.createTeamResult(*r.Team2.Score, team2),
	}
	return response
}

type PlayerMMRResultMap map[int64]types.Rating

func (m CalculationController) calculateMatch(req view.MMRCalculationRequest, playerMap PlayerMMRResultMap) (mmr.TeamV2, mmr.TeamV2, []playerInput, error) {
	if err := ensurePlayers(req); err != nil {
		return mmr.TeamV2{}, mmr.TeamV2{}, nil, err
	}

	team1 := mmr.TeamV2{
		Players: m.buildTeamPlayers(req.Team1.Players, playerMap),
		Score:   int16(*req.Team1.Score),
	}
	team2 := mmr.TeamV2{
		Players: m.buildTeamPlayers(req.Team2.Players, playerMap),
		Score:   int16(*req.Team2.Score),
	}

	// Taken before CalculateNewMMRV2, which overwrites each player's rating in place.
	inputs := startingRatings(playerMap, team1, team2)

	t1, t2 := mmr.CalculateNewMMRV2(&team1, &team2)
	return t1, t2, inputs, nil
}

func (m CalculationController) buildTeamPlayers(ratings []view.MMRCalculationPlayerRating, playerMap PlayerMMRResultMap) []mmr.PlayerV2 {
	players := make([]mmr.PlayerV2, len(ratings))
	for i, r := range ratings {
		players[i] = m.createPlayer(r, playerMap)
	}
	return players
}

func ensurePlayers(req view.MMRCalculationRequest) error {
	if len(req.Team1.Players) == 0 || len(req.Team2.Players) == 0 {
		return fmt.Errorf("each team must have at least one player")
	}
	if len(req.Team1.Players) != len(req.Team2.Players) {
		return fmt.Errorf("both teams must have the same number of players")
	}

	playerMap := make(map[int64]struct{})
	for _, team := range []view.MMRCalculationTeam{req.Team1, req.Team2} {
		for _, player := range team.Players {
			if _, exists := playerMap[player.Id]; exists {
				return fmt.Errorf("player ID %d is duplicated", player.Id)
			}
			playerMap[player.Id] = struct{}{}
		}
	}

	return nil
}

// Creates a player instance from the given MMRCalculationPlayerRating
func (m CalculationController) createPlayer(playerRating view.MMRCalculationPlayerRating, playerMap PlayerMMRResultMap) mmr.PlayerV2 {
	if player, exists := playerMap[playerRating.Id]; exists {
		return mmr.PlayerV2{
			Id:     playerRating.Id,
			Player: player,
		}
	}

	var internalRating types.Rating

	// Check if Mu and Sigma are provided; use defaults if they are nil
	if playerRating.Mu != nil && playerRating.Sigma != nil {
		internalRating = mmr.RatingForPlayer(playerRating)
	} else {
		internalRating = mmr.NewDefaultRating()
	}

	return mmr.PlayerV2{
		Id:     playerRating.Id,
		Player: internalRating,
	}
}

// createTeamResult constructs the MMRTeamResult from score and calculated team data
func (m CalculationController) createTeamResult(score int, team mmr.TeamV2) view.MMRTeamResult {
	playersResults := make([]view.PlayerMMRResult, len(team.Players))

	for i, player := range team.Players {
		// Directly use the Mu, Sigma values from the team players
		playersResults[i] = view.PlayerMMRResult{
			Id:    player.Id, // Using Initials as the unique identifier
			Mu:    player.Player.Mu,
			Sigma: player.Player.Sigma,
			MMR:   int(mmr.RankingDisplayValue(player.Player.Mu, player.Player.Sigma)),
		}
	}

	return view.MMRTeamResult{
		Score:   &score,
		Players: playersResults,
	}
}
