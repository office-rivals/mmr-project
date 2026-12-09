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
	"mmr/backend/mmr"
	view "mmr/backend/models"

	"github.com/stretchr/testify/assert"
	"github.com/stretchr/testify/require"
	"go.opentelemetry.io/contrib/bridges/otelslog"
	"go.opentelemetry.io/contrib/instrumentation/github.com/gin-gonic/gin/otelgin"
	"go.opentelemetry.io/otel/attribute"
	sdklog "go.opentelemetry.io/otel/sdk/log"
	sdktrace "go.opentelemetry.io/otel/sdk/trace"
)

const calculationMessage = "mmr calculation"

type recordedLog struct {
	message string
	attrs   map[string]slog.Value
}

type recordingHandler struct {
	mu      *sync.Mutex
	records *[]recordedLog
	attrs   []slog.Attr
}

func (h *recordingHandler) Enabled(context.Context, slog.Level) bool { return true }

func (h *recordingHandler) Handle(_ context.Context, r slog.Record) error {
	attrs := map[string]slog.Value{}
	for _, a := range h.attrs {
		attrs[a.Key] = a.Value.Resolve()
	}
	r.Attrs(func(a slog.Attr) bool {
		attrs[a.Key] = a.Value.Resolve()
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
		if r.message == calculationMessage {
			out = append(out, r)
		}
	}
	return out
}

func recordLogs(t *testing.T) *recordingHandler {
	t.Helper()
	handler := &recordingHandler{mu: &sync.Mutex{}, records: &[]recordedLog{}}
	previous := slog.Default()
	slog.SetDefault(slog.New(handler))
	t.Cleanup(func() { slog.SetDefault(previous) })
	return handler
}

func (r recordedLog) value(t *testing.T, key string, kind slog.Kind) slog.Value {
	t.Helper()
	v, ok := r.attrs[key]
	require.Truef(t, ok, "attribute %q missing", key)
	require.Equalf(t, kind, v.Kind(), "attribute %q", key)
	return v
}

func (r recordedLog) int(t *testing.T, key string) int64 {
	t.Helper()
	return r.value(t, key, slog.KindInt64).Int64()
}

func (r recordedLog) float(t *testing.T, key string) float64 {
	t.Helper()
	return r.value(t, key, slog.KindFloat64).Float64()
}

func (r recordedLog) bool(t *testing.T, key string) bool {
	t.Helper()
	return r.value(t, key, slog.KindBool).Bool()
}

// assertFlat checks the record holds scalars only: no request or response
// struct, which used to be exported as a %+v string showing pointer addresses.
func (r recordedLog) assertFlat(t *testing.T) {
	t.Helper()
	assert.NotContains(t, r.attrs, "request")
	assert.NotContains(t, r.attrs, "response")
	for key, v := range r.attrs {
		assert.Containsf(t, []slog.Kind{slog.KindInt64, slog.KindFloat64, slog.KindBool}, v.Kind(), "attribute %q", key)
		assert.NotContainsf(t, v.String(), "0x", "attribute %q", key)
	}
}

func boolPtr(v bool) *bool { return &v }

func calculationRequest(team1Score, team2Score int, team1, team2 []view.MMRCalculationPlayerRating) view.MMRCalculationRequest {
	return view.MMRCalculationRequest{
		Team1: view.MMRCalculationTeam{Score: &team1Score, Players: team1},
		Team2: view.MMRCalculationTeam{Score: &team2Score, Players: team2},
	}
}

func rated(id int64, mu, sigma float64) view.MMRCalculationPlayerRating {
	return view.MMRCalculationPlayerRating{Id: id, Mu: float64Ptr(mu), Sigma: float64Ptr(sigma)}
}

func requestedPlayers(req view.MMRCalculationRequest) []view.MMRCalculationPlayerRating {
	return append(append([]view.MMRCalculationPlayerRating{}, req.Team1.Players...), req.Team2.Players...)
}

func resultPlayers(response view.MMRCalculationResponse) []view.PlayerMMRResult {
	return append(append([]view.PlayerMMRResult{}, response.Team1.Players...), response.Team2.Players...)
}

func displayMMR(mu, sigma float64) int64 {
	return int64(mmr.RankingDisplayValue(mu, sigma))
}

// assertOutputs checks each slot's output and MMR change against the response,
// and returns the largest absolute change.
func assertOutputs(t *testing.T, record recordedLog, response view.MMRCalculationResponse) int64 {
	t.Helper()
	var maxChange int64
	for i, out := range resultPlayers(response) {
		p := fmt.Sprintf("player.%d.", i+1)
		assert.Equal(t, out.Id, record.int(t, p+"id"))
		assert.Equal(t, out.Mu, record.float(t, p+"mu_out"))
		assert.Equal(t, out.Sigma, record.float(t, p+"sigma_out"))
		assert.Equal(t, int64(out.MMR), record.int(t, p+"mmr_out"))

		startMMR := displayMMR(record.float(t, p+"mu_eff"), record.float(t, p+"sigma_eff"))
		assert.Equal(t, startMMR, record.int(t, p+"mmr_eff"))
		change := int64(out.MMR) - startMMR
		assert.Equal(t, change, record.int(t, p+"mmr_change"))
		maxChange = max(maxChange, change, -change)
	}
	return maxChange
}

func TestCalculationLogCarriesEveryInputAndOutput(t *testing.T) {
	logs := recordLogs(t)
	router := setupRouter()
	router.POST("/v1/mmr-calculation", controllers.CalculationController{}.SubmitMMRCalculation)

	softReset := rated(3, 40, 4)
	softReset.IsPreviousSeasonRating = boolPtr(true)
	req := calculationRequest(10, 7,
		[]view.MMRCalculationPlayerRating{rated(1, 30, 6), {Id: 2}},
		[]view.MMRCalculationPlayerRating{softReset, rated(4, 22, 7)},
	)

	rr := postRequest(router, "/v1/mmr-calculation", req)
	require.Equal(t, http.StatusOK, rr.Code)
	var response view.MMRCalculationResponse
	require.NoError(t, json.Unmarshal(rr.Body.Bytes(), &response))

	records := logs.calculationRecords()
	require.Len(t, records, 1)
	record := records[0]
	record.assertFlat(t)

	assert.Equal(t, int64(10), record.int(t, "team1.score"))
	assert.Equal(t, int64(7), record.int(t, "team2.score"))
	assert.Equal(t, int64(4), record.int(t, "players"))

	for i, in := range requestedPlayers(req) {
		p := fmt.Sprintf("player.%d.", i+1)
		assert.Equal(t, in.Id, record.int(t, p+"id"))
		assert.Equal(t, int64(i/2+1), record.int(t, p+"team"))
		assert.False(t, record.bool(t, p+"carried"))
		if in.Mu != nil {
			assert.Equal(t, *in.Mu, record.float(t, p+"mu_in"))
			assert.Equal(t, *in.Sigma, record.float(t, p+"sigma_in"))
		}
	}

	assert.NotContains(t, record.attrs, "player.2.mu_in", "a player sent without a rating has no input rating")
	assert.NotContains(t, record.attrs, "player.2.sigma_in")
	defaultRating := mmr.NewDefaultRating()
	assert.Equal(t, defaultRating.Mu, record.float(t, "player.2.mu_eff"))
	assert.Equal(t, defaultRating.Sigma, record.float(t, "player.2.sigma_eff"))

	assert.True(t, record.bool(t, "player.3.prev_season"))
	assert.InDelta(t, defaultRating.Mu+(40-defaultRating.Mu)/3, record.float(t, "player.3.mu_eff"), 1e-9, "soft reset keeps a third of the distance from the default")
	assert.Equal(t, defaultRating.Sigma, record.float(t, "player.3.sigma_eff"))

	for _, slot := range []int{1, 4} {
		p := fmt.Sprintf("player.%d.", slot)
		assert.False(t, record.bool(t, p+"prev_season"))
		assert.Equal(t, record.float(t, p+"mu_in"), record.float(t, p+"mu_eff"))
		assert.Equal(t, record.float(t, p+"sigma_in"), record.float(t, p+"sigma_eff"))
	}

	maxChange := assertOutputs(t, record, response)
	assert.Equal(t, maxChange, record.int(t, "max_abs_mmr_change"))
}

func TestBatchCalculationLogCarriesRatingsForward(t *testing.T) {
	logs := recordLogs(t)
	router := setupRouter()
	router.POST("/v1/mmr-calculation/batch", controllers.CalculationController{}.SubmitMMRCalculationsBatch)

	requests := []view.MMRCalculationRequest{
		calculationRequest(10, 7,
			[]view.MMRCalculationPlayerRating{rated(1, 30, 6), rated(2, 25, 5)},
			[]view.MMRCalculationPlayerRating{rated(3, 28, 6), rated(4, 22, 7)},
		),
		calculationRequest(3, 10,
			[]view.MMRCalculationPlayerRating{rated(1, 30, 6), rated(5, 26, 5)},
			[]view.MMRCalculationPlayerRating{rated(6, 24, 6), rated(7, 27, 6)},
		),
	}
	rr := postRequest(router, "/v1/mmr-calculation/batch", requests)
	require.Equal(t, http.StatusOK, rr.Code)
	var responses []view.MMRCalculationResponse
	require.NoError(t, json.Unmarshal(rr.Body.Bytes(), &responses))
	require.Len(t, responses, 2)

	records := logs.calculationRecords()
	require.Len(t, records, 2)
	for i, record := range records {
		record.assertFlat(t)
		assert.Equal(t, int64(i), record.int(t, "batch.index"))
		assert.Equal(t, int64(4), record.int(t, "players"))
		maxChange := assertOutputs(t, record, responses[i])
		assert.Equal(t, maxChange, record.int(t, "max_abs_mmr_change"))
	}

	first, second := records[0], records[1]
	assert.True(t, second.bool(t, "player.1.carried"), "player 1 played earlier in the batch")
	assert.Equal(t, 30.0, second.float(t, "player.1.mu_in"), "the requested rating is still recorded")
	assert.Equal(t, first.float(t, "player.1.mu_out"), second.float(t, "player.1.mu_eff"))
	assert.Equal(t, first.float(t, "player.1.sigma_out"), second.float(t, "player.1.sigma_eff"))
	for _, slot := range []int{2, 3, 4} {
		assert.False(t, second.bool(t, fmt.Sprintf("player.%d.carried", slot)))
	}
}

type memoryLogExporter struct {
	mu      sync.Mutex
	records []sdklog.Record
}

func (e *memoryLogExporter) Export(_ context.Context, records []sdklog.Record) error {
	e.mu.Lock()
	defer e.mu.Unlock()
	for _, r := range records {
		e.records = append(e.records, r.Clone())
	}
	return nil
}

func (e *memoryLogExporter) Shutdown(context.Context) error   { return nil }
func (e *memoryLogExporter) ForceFlush(context.Context) error { return nil }

// The OTLP path is where the request and response structs used to turn into
// pointer addresses, so check what the otelslog bridge actually exports.
func TestCalculationLogExportsScalarAttributesThroughOtelslog(t *testing.T) {
	exporter := &memoryLogExporter{}
	loggerProvider := sdklog.NewLoggerProvider(sdklog.WithProcessor(sdklog.NewSimpleProcessor(exporter)))
	tracerProvider := sdktrace.NewTracerProvider()
	t.Cleanup(func() {
		_ = loggerProvider.Shutdown(context.Background())
		_ = tracerProvider.Shutdown(context.Background())
	})

	previous := slog.Default()
	slog.SetDefault(otelslog.NewLogger("mmr-api", otelslog.WithLoggerProvider(loggerProvider)))
	t.Cleanup(func() { slog.SetDefault(previous) })

	router := setupRouter()
	router.Use(otelgin.Middleware("mmr-api", otelgin.WithTracerProvider(tracerProvider)))
	router.POST("/v1/mmr-calculation", controllers.CalculationController{}.SubmitMMRCalculation)

	req := calculationRequest(10, 7,
		[]view.MMRCalculationPlayerRating{rated(1, 30, 6), rated(2, 25, 5)},
		[]view.MMRCalculationPlayerRating{rated(3, 28, 6), rated(4, 22, 7)},
	)
	rr := postRequest(router, "/v1/mmr-calculation", req)
	require.Equal(t, http.StatusOK, rr.Code)
	var response view.MMRCalculationResponse
	require.NoError(t, json.Unmarshal(rr.Body.Bytes(), &response))

	exporter.mu.Lock()
	defer exporter.mu.Unlock()
	var exported []sdklog.Record
	for _, r := range exporter.records {
		if r.Body().AsString() == calculationMessage {
			exported = append(exported, r)
		}
	}
	require.Len(t, exported, 1)
	record := exported[0]
	assert.True(t, record.TraceID().IsValid(), "the record carries the request's trace id")

	attrs := map[string]attribute.Value{}
	record.WalkAttributes(func(kv attribute.KeyValue) bool {
		attrs[string(kv.Key)] = kv.Value
		return true
	})
	require.NotContains(t, attrs, "request")
	require.NotContains(t, attrs, "response")
	for key, v := range attrs {
		assert.Containsf(t, []attribute.Type{attribute.INT64, attribute.FLOAT64, attribute.BOOL}, v.Type(), "attribute %q", key)
		assert.Falsef(t, strings.Contains(v.Emit(), "0x"), "attribute %q=%q", key, v.Emit())
	}

	outputs := resultPlayers(response)
	for i, in := range requestedPlayers(req) {
		p := fmt.Sprintf("player.%d.", i+1)
		assert.Equal(t, in.Id, attrs[p+"id"].AsInt64())
		assert.Equal(t, *in.Mu, attrs[p+"mu_in"].AsFloat64())
		assert.Equal(t, *in.Sigma, attrs[p+"sigma_in"].AsFloat64())
		assert.Equal(t, outputs[i].Mu, attrs[p+"mu_out"].AsFloat64())
		assert.Equal(t, outputs[i].Sigma, attrs[p+"sigma_out"].AsFloat64())
		assert.Equal(t, int64(outputs[i].MMR), attrs[p+"mmr_out"].AsInt64())
	}
	assert.Equal(t, int64(10), attrs["team1.score"].AsInt64())
	assert.Equal(t, int64(7), attrs["team2.score"].AsInt64())
}
