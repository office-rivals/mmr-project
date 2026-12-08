package api_test

import (
	"context"
	"encoding/json"
	"fmt"
	"log/slog"
	"net/http"
	"strings"
	"sync"
	"testing"

	"mmr/backend/controllers"
	view "mmr/backend/models"

	"github.com/stretchr/testify/assert"
	"github.com/stretchr/testify/require"
)

const (
	loggedMu    = 42.4242
	loggedSigma = 4.2424
)

type recordedLog struct {
	message string
	attrs   map[string]string
}

type recordingHandler struct {
	mu      *sync.Mutex
	records *[]recordedLog
	attrs   []slog.Attr
}

func newRecordingHandler() *recordingHandler {
	return &recordingHandler{mu: &sync.Mutex{}, records: &[]recordedLog{}}
}

func (h *recordingHandler) Enabled(context.Context, slog.Level) bool { return true }

func (h *recordingHandler) Handle(_ context.Context, r slog.Record) error {
	attrs := map[string]string{}
	for _, a := range h.attrs {
		attrs[a.Key] = a.Value.Resolve().String()
	}
	r.Attrs(func(a slog.Attr) bool {
		attrs[a.Key] = a.Value.Resolve().String()
		return true
	})
	h.mu.Lock()
	defer h.mu.Unlock()
	*h.records = append(*h.records, recordedLog{message: r.Message, attrs: attrs})
	return nil
}

func (h *recordingHandler) WithAttrs(attrs []slog.Attr) slog.Handler {
	return &recordingHandler{mu: h.mu, records: h.records, attrs: append(append([]slog.Attr{}, h.attrs...), attrs...)}
}

func (h *recordingHandler) WithGroup(string) slog.Handler { return h }

func (h *recordingHandler) calculationRecords() []recordedLog {
	h.mu.Lock()
	defer h.mu.Unlock()
	var out []recordedLog
	for _, r := range *h.records {
		if r.message == "mmr calculation" {
			out = append(out, r)
		}
	}
	return out
}

func (h *recordingHandler) all() []recordedLog {
	h.mu.Lock()
	defer h.mu.Unlock()
	return append([]recordedLog{}, *h.records...)
}

func recordLogs(t *testing.T) *recordingHandler {
	t.Helper()
	handler := newRecordingHandler()
	previous := slog.Default()
	slog.SetDefault(slog.New(handler))
	t.Cleanup(func() { slog.SetDefault(previous) })
	return handler
}

func ratedCalculationRequest(firstId int64, team1Score, team2Score int) view.MMRCalculationRequest {
	mu, sigma := loggedMu, loggedSigma
	player := func(id int64) view.MMRCalculationPlayerRating {
		return view.MMRCalculationPlayerRating{Id: id, Mu: &mu, Sigma: &sigma}
	}
	return view.MMRCalculationRequest{
		Team1: view.MMRCalculationTeam{
			Score:   &team1Score,
			Players: []view.MMRCalculationPlayerRating{player(firstId), player(firstId + 1)},
		},
		Team2: view.MMRCalculationTeam{
			Score:   &team2Score,
			Players: []view.MMRCalculationPlayerRating{player(firstId + 2), player(firstId + 3)},
		},
	}
}

func responseRatings(responses ...view.MMRCalculationResponse) []string {
	var out []string
	for _, r := range responses {
		for _, team := range []view.MMRTeamResult{r.Team1, r.Team2} {
			for _, p := range team.Players {
				out = append(out, fmt.Sprint(p.MMR), fmt.Sprint(p.Mu), fmt.Sprint(p.Sigma))
			}
		}
	}
	return out
}

func assertNoRatingsLogged(t *testing.T, records []recordedLog, ratings []string) {
	t.Helper()
	forbidden := append([]string{fmt.Sprint(loggedMu), fmt.Sprint(loggedSigma)}, ratings...)
	for _, r := range records {
		assert.NotContains(t, r.attrs, "request")
		assert.NotContains(t, r.attrs, "response")
		for key, value := range r.attrs {
			for _, f := range forbidden {
				assert.Falsef(t, strings.Contains(value, f), "log %q attribute %q=%q contains rating %q", r.message, key, value, f)
			}
		}
	}
}

func TestCalculationLogCarriesNoRatings(t *testing.T) {
	logs := recordLogs(t)
	router := setupRouter()
	router.POST("/v1/mmr-calculation", controllers.CalculationController{}.SubmitMMRCalculation)

	rr := postRequest(router, "/v1/mmr-calculation", ratedCalculationRequest(1, 10, 7))
	require.Equal(t, http.StatusOK, rr.Code)

	var response view.MMRCalculationResponse
	require.NoError(t, json.Unmarshal(rr.Body.Bytes(), &response))

	records := logs.calculationRecords()
	require.Len(t, records, 1)
	assert.Equal(t, map[string]string{"team1.score": "10", "team2.score": "7", "players": "4"}, records[0].attrs)
	assertNoRatingsLogged(t, logs.all(), responseRatings(response))
}

func TestBatchCalculationLogCarriesNoRatings(t *testing.T) {
	logs := recordLogs(t)
	router := setupRouter()
	router.POST("/v1/mmr-calculation/batch", controllers.CalculationController{}.SubmitMMRCalculationsBatch)

	requests := []view.MMRCalculationRequest{
		ratedCalculationRequest(1, 10, 7),
		ratedCalculationRequest(5, 3, 10),
	}
	rr := postRequest(router, "/v1/mmr-calculation/batch", requests)
	require.Equal(t, http.StatusOK, rr.Code)

	var responses []view.MMRCalculationResponse
	require.NoError(t, json.Unmarshal(rr.Body.Bytes(), &responses))
	require.Len(t, responses, 2)

	records := logs.calculationRecords()
	require.Len(t, records, 2)
	for i, r := range records {
		assert.Equal(t, fmt.Sprint(i), r.attrs["batch.index"])
		assert.Equal(t, "4", r.attrs["players"])
	}
	assertNoRatingsLogged(t, logs.all(), responseRatings(responses...))
}
