# 01 — LLM Provider Layer

## Scope

This chapter records what the Nants provider client learned the hard way about talking to LLM providers. Each rule is written as an acceptance criterion for the Kodemancer provider layer. It covers four wire protocols behind one provider-agnostic chat abstraction:

- **OpenAI Chat Completions** (`POST {base}/chat/completions`). This is also the OpenAI-compatible fallback for Azure, OpenRouter and local servers.
- **OpenAI Responses** (`POST {base}/responses`), stateless (`store:false`).
- **Anthropic Messages** (`POST {endpoint}/v1/messages`).
- **Google Gemini Interactions** (`POST {endpoint}/v1beta/interactions`).

The chapter also covers what these protocols share: transport and auth, size and time limits, error taxonomy, retry and throttling, learned pacing, billing and limit classification, streaming and cut diagnosis, prompt caching, usage accounting and cancellation.

**What is not carried over:**
- **ChatGPT-plan OAuth mode** (`kind = chatgpt_plan`, spec 116–120). The new product drops it. One note is kept:
  - The plan endpoint returned SSE **without a `Content-Type`** (spec 119).
  - Its `response.completed` came with **`output: []`**, so the output had to be rebuilt from `response.output_item.done` items (spec 120).
  - Both lessons generalize, and they appear below as PRV-061 and PRV-062.
  - Everything else is excluded: plan-forbidden fields, `unsupported_capability` param removal, 401 token renewal, the `developer` role swap and plan error classes.
- **UI and i18n wording.** Notice texts in Nants are Portuguese structural markers that a parser reads back. Kodemancer needs the *semantics*: a stable code plus parameters. It does not need the strings.
- **Product-specific history shaping** (the Nanty chat alternation, spec 140) and the compaction heuristics themselves. Only their provider-facing consequences are kept (PRV-071 to PRV-073).
- **Exact numbers.** They are Nants' tuned defaults, carried as defaults. Where a number came from an incident, the rule says so.

Notation: "relax" means drop or downgrade one optional request field after an HTTP 400 that names it, then resend. "Opaque items" are provider output blocks that must be sent back byte-for-byte.

All source paths are relative to `nants-ai/`. `LC` = `src/agents/llm_client.rs`; `LC/x.rs` = `src/agents/llm_client/x.rs`.

---

## 1. Canonical model and abstraction

### PRV-001 One backend interface with optional streaming
**Rule:** All agents MUST call models through a single backend interface with two operations:
- `complete(request) -> response`.
- `complete_stream(request, on_delta) -> response`. Its default implementation delegates to `complete` and emits no deltas.

The final response object MUST be identical whether or not streaming was used. Test fakes MUST implement the same interface. Decorators (usage metering, progress, cancellation scope) MUST wrap it without changing its signature.
**Why:** Agents are tested with scripted fakes. Spec 132 added two native protocols "behind `ChatBackend`" without touching any agent.
**Source:** `src/agents/chat.rs:10-43`; `src/agents/usage.rs:388-494` (UsageBackend decorator).
**Scenarios:**
- Given a Chat SSE stream with fragmented tool calls, when it is assembled, then the result equals `parse_response` of the equivalent non-stream JSON (`chat_stream_assembles_fragmented_tool_calls_equal_to_non_streaming`).
- Given recorded Anthropic or Gemini streams, then the streamed `ChatResponse` equals the blocking one (`recorded_stream_reproduces_the_blocking_response` in both `anthropic_tests` and `gemini_tests`).

### PRV-002 Canonical request and response shape
**Rule:** The canonical request MUST carry:
- `model`
- ordered `messages` with role ∈ {system, user, assistant, tool}
- `tools` (name, description, JSON-Schema parameters)
- `effort ∈ {low, medium, high} | none`
- `response_json: bool`
- `web_search: bool`
- `web_search_max_uses: int?`
- `cache_key: string?`

A message carries:
- `content` (text)
- `tool_call_id` (required for role tool)
- `tool_calls[]` (id, name, arguments as **JSON text**)
- `provider_items` (opaque provider blocks, optional)
- `images[]` (user only)

The response carries:
- the assistant message
- `finish_reason ∈ {stop, length, tool_calls, …}`
- `usage?`
- `fallback_used` (effort was dropped)
- `web_search_calls`
- deduplicated `citations[]`
- `web_search_rejected`

**Why:** Every adapter maps to and from this one shape. Tool arguments stay text so the agent loop is protocol-neutral.
**Source:** `LC:84-300`.
**Scenarios:** Given a Chat reply whose `arguments` is a JSON object instead of a string, then `ToolCall.arguments` is its serialized text (`tool_arguments_as_json_object_are_serialized`).

### PRV-003 Effort maps to each protocol's own field; three levels only
**Rule:** Effort MUST be the closed set low, medium and high. It maps as follows:

| Protocol | Field |
|---|---|
| Chat | `reasoning_effort: "<level>"` |
| Responses | `reasoning: {effort: "<level>"}` |
| Anthropic | `thinking: {type:"adaptive"}` plus `output_config: {effort: "<level>"}` |
| Gemini | `generation_config.thinking_level: "<level>"` |

No effort means the reasoning field is omitted entirely. There MUST be no per-model version table: capabilities are discovered through the 400 relax ladder (PRV-024).
**Why:**
- The user decided on fixed low/medium/high in specs 006 and 132.
- Regex version tables and five effort levels were considered and rejected.
- Some models reject `none` with 400 (spec 007).

**Source:** `LC:1773-1795`, `LC:1969-2007`; `LC/anthropic.rs:486-552`; `LC/gemini.rs:301-363`; `src/config/schema.rs:419-424`.
**Scenarios:**
- Given effort raised from low to medium, then every adapter's body carries `"medium"` in its own field with the same model (`the_raised_effort_of_deep_think_reaches_every_adapter_of_the_nanty`).
- Given no effort, then Chat has no `reasoning_effort` (`omits_reasoning_effort_when_none`), Anthropic has no `thinking` or `output_config` (`without_effort_there_is_no_thinking_nor_output_config`), and Gemini has no `generation_config` (`without_effort_there_is_no_generation_config_and_json_goes_in_the_response_format`).

### PRV-004 Connection kinds decide protocol, endpoint and auth
**Rule:** A connection has a `kind`:
- **`api_key`** (OpenAI-compatible): free `base_url`, plus `wire_api ∈ {chat, responses}` with default `chat`.
- **`anthropic`**: fixed `https://api.anthropic.com`.
- **`google_gemini`**: fixed `https://generativelanguage.googleapis.com`.

Native kinds MAY have an advanced override URL. It must be http or https with a host and no userinfo, query or fragment, and it is stored without a trailing `/`. A trailing `/` on any base URL MUST be trimmed, and an empty base URL is a config error. The key MAY be a literal or `env:NAME`; a missing env var is a config error.
**Why:** The user asked for "provider, key, Test" with no URL or protocol to choose (spec 132 G1). A corporate proxy override is still allowed.
**Source:** `src/config/schema.rs:205-375`; `LC:667-735`.
**Scenarios:**
- Given `wire_api=responses`, then the client posts to `/responses`; given `chat`, then it posts to `/chat/completions` (`from_connection_selects_backend_by_wire_api`).
- Given `env:MISSING`, then the result is a config error (`from_connection_missing_env_is_config_error`).

---

## 2. Transport, authentication and secrecy

### PRV-005 Auth headers per kind, marked sensitive
**Rule:**

| Kind | Headers |
|---|---|
| `api_key` | only `Authorization: Bearer <key>` |
| `anthropic` | `x-api-key: <key>` and `anthropic-version: 2023-06-01`, no `Authorization` |
| `google_gemini` | `x-goog-api-key: <key>`, no `Authorization` |

Secret header values MUST be flagged sensitive, so they are excluded from HTTP-library debug output. A key that is not a valid header value MUST fail as a config error without echoing the key.
**Source:** `LC:1726-1761`.
**Scenarios:**
- `api_key_and_plan_send_only_bearer`.
- `anthropic_sends_x_api_key_and_version_without_authorization`.
- `gemini_sends_x_goog_api_key_without_authorization`.
- `auth_headers_mark_the_secret_as_sensitive_and_reject_bad_keys_without_echo`.

### PRV-006 Never follow redirects
**Rule:** The HTTP client MUST NOT follow redirects, for any provider call: chat, stream, model list or image.
**Why:** The auth header must never leak to a host named in `Location`.
**Source:** `LC:1715-1723`.
**Scenarios:** Given a 3xx response to another host, then that host receives no request and no key (`redirect_is_not_followed_and_key_is_not_sent`).

### PRV-007 Provider text never reaches the user; secrets are redacted everywhere
**Rule:**
- User-facing failures MUST use a closed vocabulary: HTTP status, timeout, connect-failed, bad-response(kind, sanitized code), invalid-config, limit(kind).
- They MUST NOT carry response bodies, URLs, keys or free provider text.
- The error snippet kept internally is capped at 300 chars, with the connection secret replaced by `***`.
- Debug output of the client, connection and messages MUST redact the key, opaque `provider_items` (they can hold `encrypted_content`) and image bytes. Debug shows only image count and size.

**Why:** Spec 088 and its global criteria: "no free remote text, secret, URL or key in message, event, log or file".
**Source:** `LC:1764-1771`, `LC:435-454`, `LC:655-664`, `LC:205-225`.
**Scenarios:**
- Given a 500 whose body contains the key, then the error has no key (`http_500_is_http_error_without_secret`, `provider_http_errors_map_to_fixed_codes_without_remote_text`).
- Given the server echoes the native key in an error body, then the key appears in no error, snippet, failure or log line (`native_key_echoed_by_the_server_never_leaks`).
- `responses_encrypted_content_stays_out_of_debug`, `debug_hides_image_bytes`, `debug_does_not_leak_key`.

### PRV-008 Sanitized provider codes
**Rule:** A provider code (`error.code`, `error.type`, `incomplete_details.reason`, `status`) MAY be shown only if both conditions hold:
- Lower-cased, it matches `^[a-z0-9_.-]{1,40}$`.
- It does not look like a secret: no prefix `sk-`, `sk_`, `key-`, `ghp_` or `xai-`, and no `_.-`-separated run of 20 or more chars that mixes letters and digits.

Otherwise the code is omitted. Numeric codes are accepted as text. When the error object is itself an SSE event, an event-type `type` (`error`, `response.*`) is not a code; use the nested `error.code`/`error.type` instead.
**Source:** `LC/bad_reason.rs:130-170`, `LC/bad_reason.rs:215-230`.
**Scenarios:** `code_is_sanitized_or_omitted`: `"Server_Error"` → `server_error`, and `"sk-x/y"` → omitted. Also `bad_reasons_carry_sanitized_provider_codes`.

---

## 3. Timeouts and size limits

### PRV-009 Request timeout vs stream idle timeout
**Rule:**
- **Non-streaming:** the per-request timeout is 120 s by default, and it is a total timeout.
- **Streaming:** the same value MUST be an *idle* timeout instead. It applies until response headers arrive and between body chunks. A total cap of 30 min (`max(30 min, timeout)`) is the only other limit.
- A live stream that keeps delivering bytes MUST NOT be cut by the 120 s value.

**Why:** Spec 080 T01. A reasoning model that emitted a delta early and then thought quietly was cut at 120 s from the start. Because a delta had already been delivered, the error was not retried.
**Source:** `LC:44-49`, `LC:1474-1491`, `LC:1640-1650`.
**Scenarios:**
- Given deltas every 100 ms for 700 ms with a 300 ms timeout, then the stream completes (`live_stream_longer_than_timeout_is_not_cut`).
- Given silence before headers, then the result is a timeout, which is retried (`stream_silent_before_headers_times_out_and_is_retried`).
- Given an idle body before any delta, then the result is a timeout, which is retried (`stream_idle_body_without_delta_times_out_and_is_retried`).

### PRV-010 Response body cap
**Rule:** Every response body (success, error, SSE or model list) MUST be capped at 16 MiB:
- Reject up front when `Content-Length` exceeds the cap.
- Otherwise abort while reading once the accumulated bytes exceed it.

The result is bad-response `too_large`, which is **not retried**.
**Source:** `LC:50-53`, `LC:1361-1378`, `LC:1584-1588`.
**Scenarios:**
- `success_body_over_limit_is_parse_error`.
- `error_body_over_limit_is_parse_error`.
- `chunked_body_without_content_length_over_limit_is_parse_error`.
- `stream_over_byte_limit_is_parse_error`.
- `too_large_and_unsupported_status_are_not_retried`.

---

## 4. Error taxonomy

### PRV-011 Closed bad-response vocabulary
**Rule:** A malformed or unsuccessful 200 response MUST map to one of these kinds:

| Kind | Meaning |
|---|---|
| `invalid_json` | the body is not the expected JSON |
| `provider_error` | `error` in the body, or an `error`/`response.failed` event |
| `incomplete` | incomplete for a reason other than max output tokens, with the reason code |
| `unsupported_status` | a status other than the known ones |
| `empty` | no text and no tool call |
| `no_final` | the stream ended without its terminal event |
| `too_large` | the body exceeded the cap |
| `throttled` | a rate or capacity code (PRV-020) |
| `transport` | the connection dropped after deltas |

Non-provider kinds such as `steps_exhausted` MUST NOT be reported as provider failures.
**Why:** Spec 088 (Test 09, Grok via Azure Foundry). Four silent `provider_bad_response` deaths in 8 minutes, with no way to tell the cause.
**Source:** `LC/bad_reason.rs:36-110`; `LC:1895-1940`, `LC:2220-2330`.
**Scenarios:** `provider_failure_maps_every_llm_error_kind`, `details_follow_the_vocabulary`.

### PRV-012 Error inside a 200 body is an error
**Rule:** A 200 body with a non-null `error` field MUST be treated as follows:
- Chat and Responses: `error`.
- Anthropic: `type:"error"` or `error`.
- Gemini: `error`.

It becomes a billing limit if the code is a billing code (PRV-022). Otherwise it is `provider_error(code)`, promoted to `throttled` if the code is a throttle code.
**Source:** `LC:1898-1900`, `LC:2223-2225`; `LC/anthropic.rs:633-637`; `LC/gemini.rs:451-454`; `LC/limit.rs:171-176`.
**Scenarios:** `parse_maps_stop_reasons_errors_and_usage` (Anthropic) and `parse_maps_statuses_errors_and_usage` (Gemini).

---

## 5. Retry and backoff

### PRV-013 Transient set
**Rule:** Only these failures are transient and retryable on the transient schedule:
- transport/DNS/connect errors
- timeouts
- HTTP 429, 500, 502, 503, 504 and 529 (Anthropic `overloaded_error`)

HTTP 400, 401, 403, 404, 422 and 501, config errors and limits MUST NOT be retried this way.
**Source:** `LC:491-504`.
**Scenarios:**
- `transient_classification`.
- `config_errors_are_not_retried` (400, 401, 403, 404 each produce exactly 1 request).
- `stream_retries_overload` (Anthropic 529).
- `unavailable_is_retried` (Gemini 503).

### PRV-014 Transient schedule and Retry-After cap
**Rule:**
- Transient retries wait 2 s, 8 s and 30 s, so there are at most 3 retries and 4 requests.
- A `Retry-After` header replaces the scheduled wait, capped at 60 s. It may be integer seconds or an IMF-fixdate HTTP date. A past, invalid or out-of-range date falls back to the schedule.
- Parsing Retry-After MUST never overflow or panic on hostile values.
- When retries are exhausted, return the **first** failure's error. If a throttle happened earlier, return the throttle error instead (it is the more informative cause).

**Source:** `LC:57-62`, `LC:505-566`, `LC:910-986`.
**Scenarios:**
- 503, 503, 200 waits [2, 8] (`http_503_then_success_is_retried_with_growing_delay`).
- `Retry-After: 5` and then `600` waits [5, 60] (`http_503_respects_retry_after_with_cap`).
- 502 ("primeira"), 503, 504, 500 makes 4 requests and returns the 502 snippet (`exhausted_retries_return_the_original_error`).
- `retry_after_parses_seconds_and_http_dates`, `huge_retry_after_headers_fall_back_to_cap_or_schedule`.

### PRV-015 Streaming: no transient retry after visible output, except a dropped connection
**Rule:** Once a text or reasoning delta has reached the consumer, transient failures (timeouts, 5xx) MUST NOT be retried; the error surfaces.
- Byte-count progress events and cut diagnostics do not count as "delivered".
- **Exception (spec 127 T01):** a transport drop after delivery counts as bad-response `transport` and is resent on the bad-response schedule (PRV-016). Nothing from the cut response was executed, because tools run only on complete responses.

**Source:** `LC:1386-1409`, `LC:962-976`.
**Scenarios:**
- Idle timeout after a delta: 1 request and no retry (`stream_idle_after_delta_times_out_without_retry`).
- A connection drop after a delta is retried with a notice (`stream_failure_after_delta_is_retried_as_bad_response`), and capped at 2 retries (`stream_failure_after_delta_stops_at_the_bad_response_limit`).
- `stream_failure_after_only_received_bytes_is_retried`.
- A half-received tool call from the cut attempt does not appear in the final result (`stream_cut_mid_tool_call_does_not_duplicate_the_call`).

### PRV-016 Bad-response retries
**Rule:**
- **Retryable kinds:** `provider_error`, `incomplete`, `empty`, `no_final`, `invalid_json`, `throttled` (on its own schedule) and `transport`. They are retried up to **2** times with the first two transient waits (2 s, 8 s), *even after deltas were delivered*.
- **Never retried:** `too_large`, `unsupported_status`, `image_unsupported` and `image_unreadable`.
- Before each retry the consumer MUST receive a "retry" notice event (reason + n/2), meaning "discard what was shown so far".
- When exhausted, return the **last** failure.

**Source:** `LC/bad_reason.rs:255-271`; `LC:950-961`; `LC:2418-2426`.
**Scenarios:**
- `response_failed_then_success_is_retried`.
- `incomplete_content_filter_three_times_fails_after_three_requests`.
- `exhausted_bad_response_returns_the_last_failure`.
- `stream_bad_response_after_delta_is_retried_with_notice`.
- `truncated_stream_is_an_error` (3 requests, then `no_final`).

---

## 6. Throttling and learned pacing

### PRV-017 Throttle schedule
**Rule:** HTTP 429 and bad-response `throttled` MUST follow their own schedule, even after deltas:
- Waits are 5, 15, 30, 60, 60 and 60 s (6 retries, 7 requests, about 4 min).
- `Retry-After` replaces the scheduled wait, capped at **120 s**.
- When exhausted, return the **last** failure (e.g. `provider_http_429`).

**Why:** Spec 089, Test 09. Azure returned HTTP 200 with `response.failed`/`no_capacity` on the 7th call in 48 s. The 2 s + 8 s retries all failed and the run died.
**Source:** `LC:63-76`, `LC:930-949`.
**Scenarios:**
- `exhausted_throttle_schedule_returns_the_last_failure_after_seven_requests` (total wait 285 s).
- `throttle_retry_after_seconds_cap_and_http_date` (7 s, then 500 s capped to 120 s, then a date about 30 s away).
- `stream_throttle_after_delta_is_retried_with_notice`.

### PRV-018 Visible, refreshed throttle notice
**Rule:**
- The wait MUST be split into steps of at most 15 s, and a notice is emitted before each step with (label, remaining seconds rounded up, attempt k, total).
- The label is the sanitized provider code, or `HTTP 429`.
- Notices MUST be structured (code + params) and never contain remote text.

**Source:** `LC:850-907`, `LC:2348-2366`.
**Scenarios:**
- A 30 s wait is notified as 30 and then 15 (`http_429_and_no_capacity_follow_the_throttle_schedule_with_notices`).
- A 40 s wait produces notices for 40, 25 and 10, with sleeps of [15, 15, 10] (`long_throttle_waits_renew_the_notice_every_15_seconds`).
- `throttle_notices_and_errors_never_carry_remote_text`.

### PRV-019 Throttle code list (generic, not per provider)
**Rule:** These codes promote `provider_error` and `incomplete` to `throttled`, and the match is case-insensitive:
`no_capacity`, `rate_limit_exceeded`, `rate_limited`, `too_many_requests`, `overloaded`, `server_overloaded`, `capacity_exceeded`, `engine_overloaded`, `model_overloaded`, `tokens_per_minute_exceeded`, `requests_per_minute_exceeded`.

The list applies to all of: `response.failed`, the stream `error` event, `error` in the body and `incomplete_details.reason`. `insufficient_quota` MUST NOT be in it (see PRV-022).
**Source:** `LC/bad_reason.rs:21-35`, `LC/bad_reason.rs:196-207`.
**Scenarios:**
- `every_throttle_code_is_retried_and_insufficient_quota_is_not`.
- `throttle_sources_in_both_protocols_become_throttled` (including `Model_Overloaded` → `model_overloaded`).

### PRV-020 Process-wide pacer per (connection id, model)
**Rule:** One in-memory pacer is shared by every client created from a connection and keyed by (connection id, model). Nothing is configured: limits come only from observation. Rules:
- **No signal means zero wait.** This must be exactly the old behavior.
- **Each request reserves its slot under a lock, in arrival order, and waits outside the lock.** Concurrent requests MUST never exceed a ceiling.
- **Cost estimate** = (sum of text lengths of content, tool names and args, provider items and tool schemas, plus 16 chars of overhead per message) / 4, plus 1500 tokens per image. Image bytes are not encoded to estimate.
- **Actual `usage` (prompt + completion) replaces the estimate** after the response.
- **A reservation dropped before the request is sent releases its slot.**
- **An internal resend** (the 400 relax ladder) counts as one more request in the window with 0 tokens and no wait.
- **Wait cap per request: 60 s.**
- **The notice is shown only when the wait exceeds 1 s.**

**Why:** Spec 089 T02. The user's words: "não quero ter que ficar definindo estes limites manualmente" (I don't want to keep setting these limits by hand). Quotas are per deployment (connection + model) and shared by all roles and projects.
**Source:** `LC/pace.rs:1-30`, `LC/pace.rs:300-440`; `LC:1000-1080`.
**Scenarios:**
- `without_any_signal_there_is_never_a_wait`.
- `concurrent_reservations_keep_arrival_order_and_never_exceed_the_ceiling`.
- `ticket_dropped_before_sending_gives_the_slot_back`.
- `usage_corrects_the_estimated_cost`.
- `internal_resends_count_as_requests_in_the_window`.
- `a_large_screenshot_does_not_stall_the_next_request_under_token_quota` (1 MiB image, no wait).
- `pairs_are_independent`.

### PRV-021 Quota headers and learned ceilings
**Rule:** Read quota headers from every response (success, error or stream). Missing or invalid values are ignored.

- **OpenAI-compatible:** `x-ratelimit-{remaining,reset,limit}-{requests,tokens}`. The reset value is integer seconds or unit components (`6m0s`, `1s`, `20ms`, `1.5s`, `1h2m`).
- **Anthropic,** used when the `x-` headers are absent: `anthropic-ratelimit-{requests,tokens}-{remaining,reset,limit}`, falling back to `input-tokens-*` for tokens. The reset is an RFC 3339 timestamp, where a past or invalid value is ignored. Also `anthropic-ratelimit-output-tokens-limit`.
- **A limit of 0 is ignored.**

Gating rules:
- If remaining requests ≤ 1, or remaining tokens < the estimate, the next request waits for the reset, capped at 60 s.
- On a 429 or `throttled`: learned ceilings = 70% of the requests and tokens observed in the previous 60 s window (minimum 1).
- Every 5 min without a new limit, the ceilings grow 25% (rounded up). Once both exceed 2× the observed values, the learned ceilings are discarded.
- A new limit recalculates them.
- The effective ceiling is the smaller of the header limit and the learned one.
- An empty window always admits a request, even one larger than the ceiling.

**Source:** `LC/pace.rs:56-240`, `LC/pace.rs:279-345`, `LC/pace.rs:457-512`.
**Scenarios:**
- `reset_formats_are_parsed_and_invalid_values_ignored`.
- `quota_headers_are_read_and_invalid_ones_ignored`.
- `anthropic_headers_are_read_with_the_rfc3339_reset`.
- `exhausted_remaining_waits_for_the_reset_with_a_60_s_cap`.
- `limit_learns_70_percent_of_the_last_minute`.
- `learned_ceilings_relax_every_5_minutes_and_are_discarded_above_double`.
- `the_smaller_of_header_and_learned_ceiling_wins`.
- `throttled_bad_response_also_teaches_the_pace`.

### PRV-022 Output-token ceiling (Anthropic/Gemini)
**Rule:** The `max_tokens` / `max_output_tokens` sent is the smallest of three values:
- the model's known limit
- the header `output-tokens-limit`
- a cap learned from a 429 that cites output tokens

The header never *raises* the model limit. A 429 that cites "output tokens" or `output_tokens` (and is not a pausing limit) reduces the value **once per pair**:
- If the number before "output tokens" (thousands separators allowed) is in [1024, current), use it.
- If the cited number is ≥ current, do not reduce and do not spend the single reduction.
- With no usable number, halve the current value, with a floor of 1024.

**Source:** `LC/pace.rs:515-545`; `LC/limit.rs:197-245`; `LC:1080-1114`.
**Scenarios:**
- `output_tokens_429_reduces_max_tokens_once`.
- `output_tokens_429_citing_a_larger_limit_keeps_the_single_reduction`.
- `output_header_above_the_model_limit_keeps_the_model_limit`.
- `gemini_max_output_tokens_follows_the_output_ceiling`.
- `output_ceiling_takes_the_header_and_one_429_reduction`.

---

## 7. Billing, spend and quota limits (pause, never retry)

### PRV-023 Account limits pause the run
**Rule:** These failures MUST become a distinct `Limit` error (billing, spend_limit or daily_quota). A limit pauses the run with a clear reason, is never retried and never teaches the pacer.

- **Any provider:**
  - every **HTTP 402**
  - a 400, 403 or 429 whose `error.type` or `error.code` (case-insensitive) is one of `billing_error`, `payment_required`, `insufficient_quota`, `credit_balance_exhausted` or `billing_hard_limit_reached`
  - the same codes in a stream `error` / `response.failed` event or in a 200 body
- **Anthropic only:**
  - 400 or 429 whose `error.message` contains `enforced_spend_limit_reached`, `spend limit`, `spend_limit` or `api usage limit`, or whose code is `enforced_spend_limit_reached` → spend_limit
  - 400 whose message contains `credit balance` → billing
- **Gemini only:** 429 with `error.code` `quota_exceeded`, or the legacy `error.status` `RESOURCE_EXHAUSTED` with a violation `quotaId` containing `PerDay` → daily_quota. The same applies to a stream `error` event with `quota_exceeded`.

Message text MUST be read only from the JSON `error.message`, and only within the connection's kind (spec 133 C-10). Echoed request text elsewhere in the body MUST NOT trigger a limit.
**Why:** Waiting a few seconds does not fix an exhausted balance. Retrying wastes time and can look like a hang.
**Source:** `LC/limit.rs:1-180`; `LC:1652-1678`; `LC/gemini.rs:785-792`.
**Scenarios:**
- `http_402_pauses_as_billing_for_every_kind`.
- `anthropic_spend_limit_pauses_without_repeating`.
- `anthropic_400_credit_and_spend_limit_pause`.
- `plain_400_mentioning_credit_outside_the_message_is_not_a_limit`.
- `openai_insufficient_quota_pauses_on_http_and_stream`.
- `gemini_daily_quota_pauses_without_repeating`.
- `spend_limit_is_recognised_in_the_anthropic_429_only`.

### PRV-024 Gemini rate-limit wait comes from the body when the header is absent
**Rule:** For a Gemini 429 without `Retry-After`, use `error.retry_delay` / `error.retryDelay` or `error.details[].retryDelay` (for example `"30s"` or `"1.5s"`). The cap is the throttle cap (120 s).
**Source:** `LC/limit.rs:184-195`; `LC/gemini.rs:625-630`.
**Scenarios:** `gemini_rate_limit_waits_for_retry_after_or_retry_delay`, `gemini_retry_delay_comes_from_the_body`.

---

## 8. Generic 400 relax ladder

### PRV-025 Relax one optional field per 400, each at most once
**Rule:** On HTTP 400, look in the error body for the name of an optional field the client added. If one is named, drop or downgrade **that field only** and resend immediately, with no backoff.
- Each field relaxes at most once per call.
- A 400 that names nothing relaxable MUST surface as an HTTP error, with no further requests.
- The response records `fallback_used` when the requested effort was dropped, and `web_search_rejected` when the requested search was dropped.
- Each step MUST be logged with a stable step name: `cache_key`, `web_search`, `reasoning_summary`, `stream_usage`, `stream`, `effort`, `thinking`, `thinking_display`, `thinking_summary` or `max_tokens`.

Matching is substring-based on the body:

| Field | Body must contain |
|---|---|
| Chat effort | `reasoning_effort` |
| Responses effort | `effort` |
| Cache key | `prompt_cache_key` |
| Web search | `web_search`, or `tool` + (`not supported` or `unsupported`) and not `effort` |

**Why:** There is no capability table: providers differ and change, so the ladder is the discovery mechanism (spec 006, spec 132).
**Source:** `LC:1195-1240`, `LC:1945-1966`, `LC:2428-2504`.
**Scenarios:**
- Exactly 2 requests (`falls_back_once_without_reasoning_effort_on_400`).
- No third request (`fallback_failure_returns_http_error_without_third_request`).
- `bad_request_without_effort_mention_is_not_retried`, `effort_fallback_requires_effort_mention`.
- `web_search_and_effort_rejections_are_both_relaxed`.
- `retry_keeps_400_fallbacks_working` (503, then 400 effort, then 200).
- `rejects_web_search_matches_only_relevant_bodies`.

### PRV-026 Streaming relax order (OpenAI protocols)
**Rule:** In streaming calls the order is:
1. `prompt_cache_key`
2. `web_search` tool
3. Responses `reasoning.summary` (only when the body mentions `summary`)
4. Chat `stream_options` (`stream_options` mentioned)
5. `stream` itself (`stream` mentioned; the call falls back to a non-stream request whose plain JSON reply is accepted)
6. effort

**Source:** `LC:2474-2504`.
**Scenarios:**
- `responses_summary_refusal_retries_once_without_summary` (the second body keeps `stream:true` and has `reasoning:{effort}` without `summary`).
- `stream_refusal_falls_back_to_plain_request_once`.
- `plain_json_response_is_accepted`.

### PRV-027 Context overflow is never a relax trigger
**Rule:** A 400 that mentions `context` MUST NOT reduce `max_tokens` or relax anything. For example, Anthropic's "input length and `max_tokens` exceed context limit". It surfaces so the caller can summarize the history.

Overflow is recognized by:
- HTTP 413
- a 400 or 422 whose code is `context_length_exceeded`
- a 400 or 422 whose body contains one of: `context length`, `maximum context`, `context window`, `prompt is too long`, `prompt too long`, `input is too long`, `too many tokens`, `exceeds the available context`, `range of input length`, `context limit`, `exceeds the maximum number of tokens`
- a stream failure with code `context_length_exceeded`

**Source:** `LC/anthropic.rs:347-349`; `LC/gemini.rs:177-179`; `src/agents/summary.rs:333-366`.
**Scenarios:** `context_overflow_is_not_a_max_tokens_reduction` (Anthropic), `context_overflow_is_not_relaxed` (Gemini).

---

## 9. OpenAI Chat Completions

### PRV-028 Chat request body
**Rule:**
- The body is `{model, messages[], tools?, reasoning_effort?, response_format?}`.
- Tools are `{type:"function", function:{name, description, parameters}}`.
- An assistant tool call is `{id, type:"function", function:{name, arguments:<string>}}`.
- A tool result is `{role:"tool", tool_call_id, content}`.
- A user message with images uses `content: [{type:"text", text}, {type:"image_url", image_url:{url:"data:<mime>;base64,…"}}]`.
- JSON mode is `response_format: {type:"json_object"}`.
- `web_search` and `cache_key` are **ignored** on Chat.

**Source:** `LC:1781-1838`.
**Scenarios:**
- `request_body_includes_tools_tool_results_and_json_mode`.
- `chat_body_sends_images_as_image_url_parts`.
- `chat_wire_ignores_web_search`, `chat_wire_body_is_unchanged_by_the_cache_key`.

### PRV-029 Chat response parsing
**Rule:**
- Take `choices[0]`; no choice means `empty`.
- `content: null` means empty text.
- A tool call's `arguments` may be a string or an object; an object is serialized.
- Usage:
  - `prompt_tokens` / `completion_tokens`
  - `prompt_tokens_details.cached_tokens` → cached
  - `completion_tokens_details.reasoning_tokens` → reasoning (already included in completion)
  - values saturate to u32

**Source:** `LC:1840-1940`.
**Scenarios:** `parses_tool_calls_usage_and_finish_reason`, `usage_details_cached_and_reasoning_are_parsed`.

### PRV-030 Chat streaming accumulation
**Rule:**
- The request adds `stream:true` and `stream_options:{include_usage:true}`.
- Each `data:` chunk:
  - `[DONE]` ends the stream.
  - A non-null `error` → error (PRV-012).
  - A non-null `usage` (often in a chunk with `choices: []`) → usage.
  - `choices[0].finish_reason` → finish.
  - `delta.reasoning_content` or `delta.reasoning` → reasoning delta.
  - `delta.content` → text, accumulated and emitted.
  - `delta.tool_calls[]` are accumulated **by `index`**: set `id` when present, concatenate `function.name` and `function.arguments`, and serialize non-string arguments.
- Unparseable data lines are ignored.
- The stream is complete only with `[DONE]` **or** a `finish_reason`. Otherwise the result is `no_final`.
- Empty deltas are not emitted.

**Source:** `LC:2561-2570`, `LC:2680-2766`.
**Scenarios:** `chat_stream_assembles_fragmented_tool_calls_equal_to_non_streaming` (two calls with arguments split across chunks; usage in a final choice-less chunk) and `truncated_stream_is_an_error`.

---

## 10. OpenAI Responses (stateless)

### PRV-031 Responses request body
**Rule:**
- The body is `{model, input[], store:false, instructions?, tools?, reasoning?, text?, prompt_cache_key?}`.
- All system messages are joined with `\n\n` into `instructions`, and the other messages become `input`.
- Never use `previous_response_id`: the whole conversation is resent.
- Tools are **flat**: `{type:"function", name, description, parameters, strict:false}`. `strict:false` MUST be explicit, because omitting it attempts strict normalization.
- A user message with images uses `content: [{type:"input_text"}, {type:"input_image", image_url:"data:…"}]`.
- A tool result is `{type:"function_call_output", call_id, output}`.
- `web_search` adds `{type:"web_search"}` to tools.
- Effort is `reasoning:{effort}`, and streaming with effort adds `reasoning.summary:"auto"`.

**Why:** Spec 007 (docs verified 2026-10-14). Function calling with some reasoning models requires Responses.
**Source:** `LC:1969-2007`, `LC:2164-2172`, `LC:2441-2453`.
**Scenarios:**
- `responses_request_uses_responses_endpoint_and_exact_body`.
- `responses_omits_optional_fields_when_unset`.
- `responses_body_sends_images_as_input_image_parts`.
- `web_search_tool_is_added_only_when_requested_on_responses`, `web_search_alone_creates_tools_array`.

### PRV-032 JSON mode needs the word "json" in input
**Rule:**
- JSON mode is `text:{format:{type:"json_object"}}`.
- If no non-system message contains "json" (case-insensitive), append a fixed hint line ("Respond in JSON."). Instructions do not count.
- The hint goes on the last user message, either its string content or its `input_text` part, separated by a blank line. With no user message, add a user message containing only the hint.

**Why:** The API rejects `json_object` with 400 when the input never mentions JSON (spec 129 T03).
**Source:** `LC:2009-2040`.
**Scenarios:** `responses_json_adds_hint_only_when_input_lacks_the_word`, `chat_wire_json_request_is_unchanged`.

### PRV-033 Opaque output items round-trip unchanged (encrypted reasoning)
**Rule:**
- The response's `output[]` items (`reasoning` with `encrypted_content`, `function_call`, `message`) MUST be stored on the assistant message as opaque items. On the next turn they MUST be resent **exactly**, followed by one `function_call_output` per call.
- Before storing, normalize each `function_call.arguments` to a string, with a missing or null value becoming `""`.
- **Drop `web_search_call` items.** They are not resendable with `store:false`; the API rejects them.
- If no opaque items exist (for example the history was rebuilt), synthesize:
  - an assistant `{role:"assistant", content}` item, only if the content is non-empty or there are no calls
  - one `{type:"function_call", call_id, name, arguments}` per call

**Why:** In stateless mode, reasoning models require the reasoning items returned with the calls. "Discarding items is a common migration error" (spec 007).
**Source:** `LC:2050-2100`, `LC:2299-2310`.
**Scenarios:**
- `responses_next_turn_resends_raw_items_and_call_outputs`.
- `responses_rebuilds_items_without_provider_items`.
- `arguments_object_is_normalized_to_string_on_resend`, `missing_arguments_is_normalized_to_empty_string_on_resend`.
- `web_search_calls_counted_citations_deduped_and_items_not_resent`.

### PRV-034 Responses status and output parsing
**Rule:**
- **Status:**
  - `completed` → ok.
  - `incomplete` with `incomplete_details.reason == "max_output_tokens"` → ok and truncated (finish `length`).
  - Any other `incomplete` → bad-response `incomplete(reason)`.
  - Any other status → `unsupported_status(status)`.
- **Text:**
  - `message` items: concatenate `output_text.text` and `refusal.refusal` parts.
  - Separate distinct message items with exactly one blank line: trim trailing whitespace of the previous text and leading newlines of the next. (Spec 126 T04: without the separator a closing ```` ``` ```` fence was glued to the next text.)
- **Citations:** `url_citation` annotations, deduplicated by URL.
- **Search count:** count `web_search_call` items.
- **Tool calls:** `function_call` uses `call_id` as the tool-call id.
- **Finish:** `tool_calls` if there are calls, else `length` if truncated, else `stop`.
- **No text and no calls** → `empty`.
- **Usage:**
  - `input_tokens` / `output_tokens`
  - `input_tokens_details.cached_tokens` → cached
  - `output_tokens_details.reasoning_tokens` → reasoning

**Source:** `LC:2207-2330`.
**Scenarios:**
- `responses_parses_reasoning_function_call_and_message`.
- `responses_incomplete_max_output_tokens_is_length`.
- `responses_without_text_or_tool_call_is_parse_error`.
- `distinct_message_items_are_joined_with_a_paragraph_break`.

### PRV-035 Responses streaming events
**Rule:**
- **Event type:** taken from JSON `type`, falling back to the SSE `event:` name.
- **Deltas:**
  - `response.reasoning_summary_text.delta` and `response.reasoning_text.delta` → reasoning delta.
  - `response.output_text.delta` → text delta.
- **`response.output_item.done`:** store `item` by `output_index` (or next index).
- **`response.completed` / `response.incomplete`:** final.
  - The final object is `event.response`. If its `output` is missing, null or empty, assemble it from the stored items in index order. If it is filled, it stays the source of truth and items are not merged, to avoid duplication.
  - Usage and status always come from the final event.
  - Parse it with the non-stream parser.
- **`response.failed`:** error from `response.error`.
- **`error`:** error from `error` (nested or top-level code).
- **No final event:** `no_final`.

**Why:** Spec 120. The plan endpoint sent `response.completed` with `output: []` and real text only in item events. The answer was read as "empty" while 2,000 characters had streamed.
**Source:** `LC:2572-2595`, `LC:2636-2675`.
**Scenarios:**
- `responses_stream_emits_deltas_and_final_matches_non_streaming`.
- `api_key_stream_with_filled_output_ignores_output_items`.
- `api_key_stream_with_empty_output_uses_the_items` (including `response.incomplete`).
- `error_events_are_errors_without_remote_text`.

---

## 11. Anthropic Messages

### PRV-036 Messages request body
**Rule:**
- **`system`:** an array of text blocks from the non-empty system messages.
- **`messages`:** consecutive blocks with the same role are **merged** into one message.
- **Tool results:** `{type:"tool_result", tool_use_id}` blocks in a `user` message. `content` is omitted when the result is empty.
- **Within each user message**, `tool_result` blocks MUST come before any text, using a stable sort.
- **Images:** `{type:"image", source:{type:"base64", media_type, data}}`.
- **Tools:** `{name, description, input_schema}`.
- **`max_tokens`** is mandatory (PRV-038).
- **`stream:true`** is added on the agent path.

**Source:** `LC/anthropic.rs:405-552`.
**Scenarios:** `exact_body_from_the_chat_request` and `request_goes_to_messages_with_the_anthropic_headers`.

### PRV-037 History-only tools must be declared
**Rule:** If the request declares no tools but the history contains `tool_use` blocks, as in a history-summary call, declare each used tool name once, in order. Each gets the fixed description "tool used earlier in this conversation; do not call now" and `input_schema: {type:"object"}`.
**Why:** The API rejects `tool_use` and `tool_result` blocks without declared tools. Gemini does not need this; live-verified.
**Source:** `LC/anthropic.rs:62-66`, `LC/anthropic.rs:471-484`, `LC/anthropic.rs:510-515`.
**Scenarios:** `request_without_tools_declares_the_tools_of_the_history`; contrast with Gemini `request_without_tools_keeps_the_history_steps`.

### PRV-038 max_tokens resolution
**Rule:** `max_tokens` is the smallest of:
- the known limit for (endpoint, model), defaulting to **32000** if unknown
- the output ceiling (PRV-022)

The known limit comes from the Models API (`max_tokens`) or is learned from a 400:
- On a 400 that mentions `max_tokens` (and not `context`), reduce **once**.
  - If the body contains numbers in [1024, current), use the largest of them and **remember** it per (endpoint, model) as "learned". The Models API may lower a learned value but never raise it in the same process.
  - Otherwise use 8192 if it is smaller than the current value, and remember nothing.
- A second refusal surfaces as an error.
- Values below 1024 are never stored.

**Source:** `LC/anthropic.rs:52-58`, `LC/anthropic.rs:96-149`, `LC/anthropic.rs:383-396`.
**Scenarios:**
- `max_tokens_is_reduced_once_and_remembered`.
- `fallback_reduction_is_not_remembered`.
- `max_tokens_refused_twice_is_an_error`.
- `known_max_tokens_from_the_models_list_is_used`.

### PRV-039 Thinking ladder
**Rule:** With effort, start with `thinking:{type:"adaptive", display:"summarized"}` and `output_config:{effort}`. Recent models omit thinking text by default, and `display` makes the summary visible.

The 400 relax order is:
1. A web-search mention → web ladder (PRV-042).
2. `budget_tokens` while on `enabled` → thinking off.
3. `display` → drop `display`.
4. `context` → no relax (PRV-027).
5. `max_tokens` → reduce (PRV-038).
6. `thinking` or `adaptive`:
   - adaptive → `enabled` with `budget_tokens` (low 2048, medium 8192, high 16384, then `min(want, max_tokens/2)`, at least 1024, and only if < max_tokens; otherwise off)
   - enabled → off
7. `output_config` or `effort` → drop `output_config`.

`fallback_used` = effort requested and thinking ended off.
**Source:** `LC/anthropic.rs:285-380`, `LC/anthropic.rs:536-549`.
**Scenarios:**
- `thinking_ladder_goes_adaptive_enabled_then_off` (budget ≥ 1024 and < max_tokens; `output_config` kept).
- `ladder_drops_the_display_first`.
- `ladder_drops_the_effort_when_output_config_is_refused_and_stops_there`.
- `unrelated_400_is_not_relaxed`.
- `stream_relaxes_the_thinking_on_400`.

### PRV-040 Thinking blocks round-trip with signatures
**Rule:**
- The response `content[]` blocks MUST be stored unchanged as opaque items and resent unchanged on the next turn. This covers `thinking` with `signature`, `redacted_thinking`, `text`, `tool_use`, `server_tool_use` and every `*_tool_result`.
- Empty text blocks are filtered out, because the API rejects them.
- Opaque items are used only if **all** of them are Anthropic blocks. Otherwise the assistant turn is rebuilt from text plus `tool_use{id, name, input}`.
- `input` MUST be a JSON object: invalid or non-object arguments become `{}`.

**Source:** `LC/anthropic.rs:68-94`, `LC/anthropic.rs:420-449`.
**Scenarios:**
- `second_turn_resends_thinking_with_signature_and_usage_is_summed`.
- `streamed_turn_is_resent_unchanged`.
- `server_tool_blocks_are_anthropic_blocks`.

### PRV-041 Response parsing, JSON fence and refusal
**Rule:**
- **Text:** consecutive text blocks are one text and are concatenated without a separator, because citations split text into blocks. Text blocks separated by other blocks are joined with a paragraph break.
- **Tool calls:** a `tool_use` input of null becomes `"{}"`.
- **Finish:** `tool_calls`, else `length` on `stop_reason:"max_tokens"`, else `stop`.
- **No text and no calls:**
  - `stop_reason:"refusal"` → `incomplete(refusal)`.
  - Otherwise `empty`, except during `pause_turn`.
- **JSON:** there is no structured-output field.
  - Append the JSON hint as a user text block when no message (system included) mentions "json".
  - Strip a surrounding ```` ```json … ``` ```` or bare ```` ``` ```` fence from the reply.

**Source:** `LC/anthropic.rs:572-577`, `LC/anthropic.rs:620-760`.
**Scenarios:** `json_request_uses_the_text_instruction_and_unwraps_the_fence` and `parse_maps_stop_reasons_errors_and_usage`.

### PRV-042 Anthropic web-search ladder and learned downgrade
**Rule:** When search is requested and `web_search_max_uses != 0`, insert the server tool at tools[0] as `{type, name:"web_search", max_uses?}`:
- It starts as `web_search_20260209` (dynamic filtering). Do not declare `code_execution` alongside it.
- A 400 mentioning `web_search` or "web search" steps the type down to `web_search_20250305` (basic), and then to none.
- A dynamic-mode response with HTTP 200 where every `web_search_tool_result` is an error object and one has `error_code:"invalid_tool_input"` is treated as a dynamic refusal. The client steps down to basic **and remembers basic per (endpoint, model)**, and later calls start at basic. Seen live with `claude-haiku-5-5`, 2026-10-27.
- On stream, the first such result before any successful search ends the read. A "retry" notice tells the UI to discard what was shown, and the request is resent with basic.
- Usage from the discarded attempt is added to the final usage.

`web_search_rejected` is true only when the ladder reached none. A history with search blocks is sent without the tool when the request does not ask for search. If a 400 then cites search, declare basic with `max_uses:1` once.
**Source:** `LC/anthropic.rs:20-31`, `LC/anthropic.rs:150-200`, `LC/anthropic.rs:324-345`, `LC/anthropic.rs:557-570`, `LC/anthropic.rs:1061-1130`.
**Scenarios:**
- `web_search_goes_in_the_body_with_max_uses`.
- `web_search_ladder_goes_dynamic_basic_then_off`.
- `invalid_search_input_on_dynamic_goes_basic_and_is_remembered`.
- `invalid_search_input_on_basic_is_kept`.
- `stream_invalid_search_input_on_dynamic_goes_basic`.
- `history_with_search_declares_the_tool_only_after_a_refusal`.

### PRV-043 pause_turn continuation
**Rule:** On `stop_reason:"pause_turn"`, the server loop hit its limit. Continue by resending the same request with the received content appended as the final `assistant` message, merged into the last message if it is already an assistant message. Do not add a new user message.
- Up to **5** continuations per call.
- `max_uses` for a continuation is what remains after searches already used. When nothing remains, drop the tool (this is not a rejection).
- The final response joins blocks in order and sums usage and search counts.
- Past the cap: with text or calls the finish is `stop`; without them the result is `incomplete(pause_turn)`.
- A 400 on a continuation surfaces as an error, with no loop.

**Source:** `LC/anthropic.rs:76-82`, `LC/anthropic.rs:270-290`, `LC/anthropic.rs:760-826`.
**Scenarios:**
- `pause_turn_continues_with_the_assistant_content_and_sums_usage`.
- `pause_turn_with_the_searches_spent_continues_without_the_tool`.
- `pause_turn_stops_after_the_continuation_cap`.
- `http_400_on_a_pause_turn_continuation_is_an_error`.
- `stream_pause_turn_continues`.

### PRV-044 Anthropic search accounting and sources
**Rule:**
- **Search count:** `usage.server_tool_use.web_search_requests`.
- **Sources:** text-block `citations[].url`, deduplicated. Only if there are none, use the `web_search_result` items of `web_search_tool_result` blocks, in order and deduplicated. Dynamic filtering often does not cite.
- **Search error results** (an object, not an array) are kept and resent unchanged.

**Source:** `LC/anthropic.rs:645-708`.
**Scenarios:**
- `two_turns_count_cite_and_resend_the_search_blocks`.
- `without_citations_the_sources_are_the_search_results`.
- `search_error_result_is_kept_and_resent`.

### PRV-045 Anthropic stream accumulation
**Rule:**
- **Event type:** JSON `type`, falling back to the SSE name.
- **`message_start`:** merge `message.usage`.
- **`content_block_start`:**
  - Insert the block at `index`.
  - Deltas that arrived *before* the start for that index MUST be merged into it, not discarded: `text`, `thinking` and `signature` are appended and `citations` are extended.
- **`content_block_delta`:**
  - `text_delta` → append and emit text.
  - `thinking_delta` → append and emit reasoning.
  - `signature_delta` → append to `signature`.
  - `input_json_delta` → buffer `partial_json`.
  - `citations_delta` → push.
- **`content_block_stop`:** close the input. Valid object JSON replaces `input`. An empty buffer keeps the start's `input`. Invalid JSON (a cut) becomes `{}`.
- **`message_delta`:** set `stop_reason` and merge `usage`; non-null fields override, since they are totals.
- **`message_stop`:** done.
- **`error`:** error.
- **Finish:**
  - Without `message_stop` *and* without `stop_reason`, the result is `no_final`.
  - Blocks without a `type` (a delta with no start) MUST be dropped, because resending them would be rejected.
  - The assembled message goes through the non-stream parser.

**Source:** `LC/anthropic.rs:858-1056`.
**Scenarios:**
- `recorded_stream_reproduces_the_blocking_response`.
- `out_of_order_blocks_and_early_deltas_are_kept`.
- `delta_without_start_leaves_no_untyped_block`.
- `truncated_tool_json_becomes_an_empty_object`.
- `stream_without_message_stop_is_a_cut_with_the_diagnosis`.
- `stream_error_event_is_a_provider_error`.

### PRV-046 Anthropic usage
**Rule:**
- prompt = `input_tokens + cache_read_input_tokens + cache_creation_input_tokens` (the three are disjoint)
- cached = `cache_read_input_tokens`
- cache_write = `cache_creation_input_tokens`
- reasoning = `output_tokens_details.thinking_tokens`, falling back to `reasoning_tokens`
- completion = `output_tokens`

**Why:** Spec 132 T02. Cost must price the cache write (≈1.25×) and the read (≈0.1×) separately.
**Source:** `LC/anthropic.rs:604-618`.
**Scenarios:** `second_turn_resends_thinking_with_signature_and_usage_is_summed`; live test `anthropic_live_cache`.

---

## 12. Gemini Interactions

### PRV-047 Interactions request body
**Rule:**
- The body is `{model, store:false, input[], system_instruction?, tools?, response_format?, generation_config?}`.
- **System:** non-empty system messages are joined with `\n\n` into the `system_instruction` string.
- **User:** consecutive user content merges into one `{type:"user_input", content:[{type:"text",text}, {type:"image", mime_type, data:<base64>}]}`.
- **Tool result:** `{type:"function_result", name, call_id, result:{content:[{type:"text", text}]}}`.
  - `name` is looked up from the calls in the history. If not found, use the placeholder `"function"`, because the API rejects an empty name.
  - An empty result is sent as empty text (accepted live).
- **Tools:** flat `{type:"function", name, description, parameters}`. `{type:"google_search"}` goes at index 0 when search is requested.
- **JSON:** `response_format:{type:"text", mime_type:"application/json"}`, with no schema.
- **Effort:** `generation_config.thinking_level` plus `thinking_summaries:"auto"`. There is no `thinking_budget` in Interactions.
- **`max_output_tokens`:** only when the limit is known (Models API `outputTokenLimit`, learned, or the output ceiling).

**Source:** `LC/gemini.rs:1-50`, `LC/gemini.rs:205-363`.
**Scenarios:**
- `exact_body_from_the_chat_request`.
- `request_goes_to_interactions_with_the_gemini_header`.
- `without_effort_there_is_no_generation_config_and_json_goes_in_the_response_format`.
- `max_output_tokens_is_known_reduced_once_and_remembered`.

### PRV-048 Thought signatures and the bypass signature
**Rule:**
- Returned steps are stored as opaque items and resent exactly: `thought` with `signature`, `model_output`, `function_call`, and internal tool `*_call`/`*_result` steps that carry a `signature`. Empty `model_output` steps are filtered out.
- The API rejects a `function_call` without a signed `thought` before it (`invalid_request`, verified live 2026-10-27). So when a turn is rebuilt, or compaction removed its thoughts, insert **once**, before the first `function_call`, the documented bypass step `{type:"thought", signature:"skip_thought_signature_validator"}`.
- Do not insert it when a real thought already precedes the call.
- **Distinguishing Gemini steps from Responses items:** a Gemini `function_call` has only `id`, while a Responses one has `call_id`. A turn counts as Gemini only if all items are steps and at least one is a `thought` or `model_output`.

**Source:** `LC/gemini.rs:66-100`, `LC/gemini.rs:262-292`.
**Scenarios:**
- `second_turn_resends_the_signed_steps_unchanged_and_usage_is_summed`.
- `two_calls_in_a_turn_are_resent_with_one_result_each`.
- `remounted_turn_with_two_calls_gets_the_bypass_once`.
- `rewriting_a_stored_call_drops_the_thought_and_resends_the_bypass`.

### PRV-049 Gemini relax ladder
**Rule:** On a 400, in this order:
1. A body mentioning `google_search`, `google search` or `grounding` → drop search.
2. `thinking_summaries` or "thinking summaries" → drop summaries.
3. `context` → none (overflow).
4. `max_output_tokens` (once) → reduce, using the same number logic as PRV-038 and remembering the learned value.
5. `thinking` → drop `thinking_level` and summaries. Seen live: "Thinking level THINKING_LEVEL_MINIMAL is not supported for this model".

Each step happens at most once.
**Source:** `LC/gemini.rs:160-200`.
**Scenarios:**
- `thinking_ladder_drops_the_summaries_then_the_level`.
- `ladder_relaxes_each_step_once`.
- `unrelated_400_is_not_relaxed`.
- `search_refused_relaxes_once_to_no_search`.

### PRV-050 Gemini response parsing and usage
**Rule:**
- **Status:** `completed`, `requires_action` and `incomplete` are accepted; anything else is `unsupported_status`.
- **No text and no calls:** `incomplete` → `incomplete(max_output_tokens)`; otherwise `empty`.
- **Finish:** `tool_calls`, else `length` on `incomplete`, else `stop`.
- **Text:** the text parts of one `model_output` are a single text, and separate outputs are joined with a paragraph break.
- **`function_call`:** `arguments` may be null (→ `"{}"`), a string, or an object (serialized).
- **Usage** (verified live):
  - prompt = `total_input_tokens` (which already includes cached) + `total_tool_use_tokens`
  - completion = `total_output_tokens + total_thought_tokens` (disjoint; thinking is billed as output)
  - cached = `total_cached_tokens`
  - reasoning = `total_thought_tokens`

**Source:** `LC/gemini.rs:28-31`, `LC/gemini.rs:365-497`.
**Scenarios:** `parse_maps_statuses_errors_and_usage`, `second_turn_resends_the_signed_steps_unchanged_and_usage_is_summed`.

### PRV-051 Gemini search accounting and sources
**Rule:**
- **Search count:** the sum over `google_search_call` steps of `arguments.queries.length`, with a minimum of 1 per call. Do **not** add `grounding_tool_count`, which would double-count.
- **Sources:** `url_citation` annotations of the text, deduplicated. Only if there are none, use the items in `google_search_result.result[]` that carry a `url`, in order and deduplicated.
- **`search_suggestions`:** the widget (Google search links only) is never a source, so no sources are invented.
- **Cut streams:** their queries are not counted.
- **Search limit:** there is no `max_uses`. The caller enforces the limit by counting and removing the tool once the limit is spent (`max_uses == 0` → no tool).

**Source:** `LC/gemini.rs:35-50`, `LC/gemini.rs:383-447`.
**Scenarios:**
- `search_is_counted_cited_and_resent_unchanged`.
- `without_citations_the_sources_are_the_search_results`.
- `search_suggestions_alone_yield_no_sources`.
- `citations_in_the_text_win_over_the_search_results`.
- `google_search_goes_in_the_tools_when_requested`.

### PRV-052 Gemini stream accumulation
**Rule:**
- **Event type:** JSON `event_type`, falling back to the SSE name.
- **`step.start`:** insert `step` at `index` and apply any deltas buffered for that index, in order.
- **`step.delta`:**
  - Emit deltas: `text` → text; `thought_summary` → reasoning, from `content.text`.
  - `arguments_delta` buffers `arguments`.
  - Apply to the step, or buffer if the start has not arrived yet.
- **Applying a delta to a step:**
  - `text` → merged into the last text part.
  - `text_annotation_delta` → annotations appended to the last text part.
  - `thought_summary` → appended to `summary`.
  - `thought_signature` → appended to `signature`.
  - A delta whose type equals the step type (internal tools) → copy its fields, with `signature` **appended** (the start carries an empty one).
- **`step.stop`:** close arguments. A valid object replaces them, an empty buffer keeps the start's arguments, and invalid JSON becomes `{}`.
- **`interaction.completed`:** take status and usage, then done.
- **`error`:** daily quota → limit; otherwise error.
- **No `interaction.completed`:** `no_final`, even when a `[DONE]` arrived.
- **Untyped steps:** dropped.

**Source:** `LC/gemini.rs:632-817`.
**Scenarios:**
- `recorded_stream_reproduces_the_blocking_response`.
- `early_deltas_are_kept_and_orphans_leave_no_untyped_step`.
- `truncated_arguments_become_an_empty_object`.
- `stream_without_completed_is_a_cut_with_the_diagnosis`.
- `stream_error_event_is_a_provider_error`.

---

## 13. Streaming (common) and cut diagnosis

### PRV-053 Incremental SSE parser
**Rule:**
- Split on `\n`, trimming a trailing `\r` (CRLF).
- A blank line dispatches the event.
- Lines starting with `:` are comments.
- `field: value` strips one leading space from the value.
- `event` sets the name.
- Multiple `data` lines join with `\n`.
- An event with no data is not dispatched.
- At end of stream, a pending unterminated `data:` line is flushed.
- Chunk boundaries can fall anywhere, including inside a line.

**Source:** `LC:2506-2558`.
**Scenarios:** `sse_parser_handles_split_chunks_and_crlf`.

### PRV-054 Detect SSE by request and body, not only Content-Type
**Rule:** Treat a 200 response as SSE if any of the following holds:
- `Content-Type` contains `text/event-stream`.
- `Content-Type` is absent, the request asked to stream, and the first non-whitespace bytes (after stripping a UTF-8 BOM) start with `event:`, `data:`, `id:`, `retry:` or `:`.

Otherwise parse the whole body as the non-stream JSON (respecting the cap). This is how a stream request answered with plain JSON is accepted. A body that is neither yields `invalid_json`, with no remote text.
**Why:** Spec 119. A production endpoint returned a perfect SSE stream with no `Content-Type` at all, and it was misread as "stream without final event".
**Source:** `LC:1520-1540`, `LC:1623-1638`, `LC:1688-1696`.
**Scenarios:**
- `stream_without_content_type_is_read_as_sse`.
- `non_sse_body_without_content_type_is_a_clear_error`.
- `sse_is_recognized_by_the_start_of_the_body`.
- `non_sse_reply_on_the_stream_path_is_parsed_as_blocking` (Anthropic and Gemini).

### PRV-055 Delta events to the consumer
**Rule:** The streaming callback receives these events:

| Event | Meaning | Marks "delivered"? |
|---|---|---|
| `Reasoning(text)` | reasoning text | yes |
| `Text(text)` | answer text | yes |
| `Retry(notice)` | discard what was shown; a retry or throttle wait is happening | no |
| `Received(bytes_so_far)` | progress, after every chunk | no |
| `Cut(diagnosis)` | the stream was cut | no |

Empty text or reasoning deltas MUST NOT be emitted.
**Source:** `LC:2332-2346`, `LC:2606-2614`, `LC:1394-1401`.
**Scenarios:** `stream_reports_received_bytes_growing_to_body_size` and `stream_failure_after_only_received_bytes_is_retried`.

### PRV-056 Cut diagnosis with bounded memory
**Rule:** When a stream is cut, emit a `Cut` diagnosis *before* the error propagates. A cut is a timeout, a transport failure, or a bad response other than `provider_error` / `throttled`. HTTP errors, config errors and limits are not cuts. The diagnosis contains:
- reason, elapsed ms since send, bytes received and events received
- the top 8 event kinds (at most 64 distinct names, each sanitized to `[A-Za-z0-9_.-]` and at most 64 chars; overflow goes to `other`)
- generated character count
- head and tail of generated text, each at most 2048 bytes, plus a 512-byte margin kept so secret redaction runs **before** trimming; the truncated edge loses the margin
- the provider-reported usage if any was seen, otherwise an estimate: prompt = request estimate, completion = max(ceil(chars/4), pieces)

If no usage was reported and zero events arrived, no cost is recorded. The full response is never stored. The connection key is redacted from the snippets.
**Why:** Spec 114 T05. Cut responses were billed but invisible in cost accounting.
**Source:** `LC/cut.rs:1-260`; `LC:1550-1562`.
**Scenarios:**
- `too_large_cut_delivers_bounded_redacted_diagnosis`.
- `idle_timeout_after_some_text_is_a_cut`.
- `native_cut_diagnosis_redacts_the_key`.
- `stream_error_event_is_a_provider_error` (no cut emitted).

---

## 14. Tool-call ids, opaque items and history edits

### PRV-057 Tool result requires its call id
**Rule:** In the Responses, Anthropic and Gemini bodies, a tool-role message without `tool_call_id` MUST fail locally with a static config error, before sending.
**Source:** `LC:1942-1943`, `LC:2066-2071`; `LC/anthropic.rs:496-500`; `LC/gemini.rs:319-321`.
**Scenarios:** `tool_result_without_call_id_is_static_error`.

### PRV-058 Synthetic ids for missing call ids, mirrored into opaque items
**Rule:**
- If a provider returns tool calls with empty ids, assign `<prefix>-synth-<n>`. `n` comes from a counter that is monotonic per run and skips ids already present in the history or the response.
- Every call id MUST be unique across the history and the response. A duplicate fails *before* any tool runs.
- After substitution, mirror each id into the opaque items, positionally, in this field:

| Protocol | Field |
|---|---|
| Responses `function_call` | `call_id` |
| Anthropic `tool_use` | `id` |
| Gemini `function_call` | `id` |

**Why:** Without mirroring, the resent `function_call_output` would reference an id the opaque item does not have.
**Source:** `LC:2101-2127`; `src/agents/llm_agents.rs:2866-2899`.
**Scenarios:**
- `responses_synthetic_call_id_is_mirrored_in_provider_items`.
- `synthetic_ids_are_mirrored_in_tool_use_blocks`, `synthetic_ids_are_mirrored_in_function_call_steps`.
- `synthetic_id_colliding_with_real_later_id_is_port_error`.

### PRV-059 Editing stored call arguments invalidates reasoning signatures
**Rule:** When history compaction rewrites a stored call's arguments:
- update them in the opaque item as well: Responses `arguments` (string), Anthropic `tool_use.input` (object; only when the new arguments are a JSON object), Gemini `function_call.arguments` (object)
- in Anthropic and Gemini, **drop the thinking or thought blocks of that turn**, because their signatures bind to the original content. Gemini then gets the bypass thought (PRV-048).

**Source:** `LC:2129-2147`; `LC/anthropic.rs:826-846`; `LC/gemini.rs:495-515`.
**Scenarios:** `rewriting_a_stored_tool_use_drops_the_thinking_of_that_turn` and `rewriting_a_stored_call_drops_the_thought_and_resends_the_bypass`.

### PRV-060 Changed prefix releases Anthropic reasoning
**Rule:** When the history *before* an assistant turn was altered, for example by compaction, the Anthropic thinking and redacted_thinking blocks of that turn MUST be dropped. Its other blocks stay unchanged.
**Why:** Spec 133 T04 (C-03). Thinking signatures are bound to the prefix they were produced in.
**Source:** `LC:2148-2155`; `LC/anthropic.rs:847-855`.
**Scenarios:** `released_turn_goes_without_thinking`.

---

## 15. Generalized lessons from the dropped ChatGPT-plan path

### PRV-061 Missing Content-Type on SSE
**Rule:** See PRV-054. The SSE detection there MUST be implemented for every protocol, because a real endpoint returned SSE with no `Content-Type` (spec 119).
**Source:** `.sdd/specs/119-stream-plano-sem-content-type/spec.md`.
**Scenarios:** `stream_without_content_type_is_read_as_sse`.

### PRV-062 Empty final output with item events
**Rule:** See PRV-035. Every Responses stream MUST assemble the output from `output_item.done` items when the final `output` is empty (spec 120).
**Source:** `.sdd/specs/120-saida-plano-pelos-itens/spec.md`.
**Scenarios:** `api_key_stream_with_empty_output_uses_the_items`.

---

## 16. Prompt caching and usage accounting

### PRV-063 Anthropic cache_control anchors
**Rule:** Put `cache_control:{type:"ephemeral"}` on these stable anchors only, using at most 4 breakpoints in total (the API limit):
1. the last `system` block
2. the last tool
3. the last content block of the last `user` message

To keep the prefix stable, data that changes MUST go at the end of the prompt.
**Source:** `LC/anthropic.rs:579-600`.
**Scenarios:** `exact_body_from_the_chat_request` (cache_control on the three anchors); live test `anthropic_live_cache`.

### PRV-064 OpenAI Responses prompt_cache_key
**Rule:** The Responses body carries `prompt_cache_key`, which must stay stable within one conversation history. It is omitted when empty and ignored on Chat. A 400 that names `prompt_cache_key` drops it once, and this is relaxed **first**.

The key format is `<app>-<12-hex sha256(project path)>-<session id>-<8-hex sha256(opening)>`:
- **Opening:** the leading system messages plus the first message after them. Hash only the text, not images.
- **Session id:** role, task and attempt.
- **Length:** at most 64 chars. Above that, the session part is replaced by a 12-hex hash.
- **No raw path or personal data** may appear in the key.

**Why:**
- Spec 122. 82–95% of input is a resend of the previous call's context, so the cache drives cost.
- The opening hash changes the key when a new history starts within the same session, such as the developer restarting after a failed test cycle.

**Source:** `src/agents/usage.rs:128-158`; `LC:2042-2048`, `LC:2001-2003`.
**Scenarios:**
- `cache_key_identifies_project_session_and_history`.
- `responses_body_carries_the_prompt_cache_key`.
- `cache_key_refusal_retries_once_without_the_key`.
- `stream_cache_key_goes_on_responses_and_is_dropped_when_refused`.

### PRV-065 Gemini caching is implicit and best-effort
**Rule:**
- Gemini has no explicit cache markers. Keep the prefix byte-stable, including across runs, and read `total_cached_tokens`.
- A missing cache read MUST NOT be treated as a failure.

**Why:** Live (2026-10-28): within one run no fresh prefix was read back even with pauses of 8–60 s. A stable prefix in a later run read 2,056 of 4,094 tokens.
**Source:** `LC/gemini_tests.rs` (`gemini_live_cache` doc).
**Scenarios:** `gemini_live_cache` (an ignored live test; a cache miss is only a warning unless `REQUIRE_CACHE=1`).

### PRV-066 Normalized usage semantics
**Rule:** Usage across protocols MUST be normalized as follows:
- `prompt` = all input tokens, including cache reads and writes
- `completion` = all output tokens, including reasoning
- `cached` = cache read, a subset of prompt
- `reasoning` = a subset of completion
- `cache_write` = a subset of prompt; only Anthropic reports it, and it is null elsewhere

Values saturate at u32::MAX. Any usage reported in a cut stream is recorded. A response with no usage but with `web_search_calls > 0` is recorded with zero tokens, so the search fee is counted.
**Source:** `LC:260-286`; `LC/anthropic.rs:604-618`; `LC/gemini.rs:365-375`; `src/agents/usage.rs:404-430`.
**Scenarios:** see PRV-029, PRV-034, PRV-046 and PRV-050.

### PRV-067 Cache-aware compaction economics
**Rule:** A history compaction that removes R tokens but invalidates I tokens of cached prefix is worthwhile only if `R × p_read × H ≥ I × max(0, p_rewrite − p_read)`, where:
- H = horizon in calls
- p_read = the cached-input price, or the input price if there is none
- p_rewrite = the cache-write price if billed, else the input price

With a cold cache, or I = 0, compaction pays whenever R > 0. Without a price, fall back to a size-only rule.
**Why:** Spec 133 C-01, Test 10. Removing 241 tokens re-bought a 36k-token prefix.
**Source:** `src/agents/cache_cost.rs:1-60`.
**Scenarios:** `small_removal_with_large_prefix_does_not_pay`, `without_cache_discount_compaction_always_pays`, `prices_fall_back_to_the_input_price`.

---

## 17. Cancellation

### PRV-068 Every wait is cancellable within one second
**Rule:** Retry, throttle and pacing waits MUST observe a cancel signal. The signal is either attached to the client or inherited from an ambient per-task scope, so wrapper backends do not need to pass it. The client polls it every 200 ms. On cancel:
- **During a retry or throttle wait:** return the error of the failure that caused the wait, with no further request.
- **During a pacing wait:** the request is never sent, the slot is released, and a non-retried "pace stopped" error is returned.

Throttle and pacing waits MUST NOT count as idle time for outer chat deadlines.
**Source:** `LC:466-477`, `LC:817-850`, `LC:1004-1030`.
**Scenarios:**
- `cancel_during_throttle_wait_returns_quickly`.
- `cancel_scope_stops_any_retry_wait`.
- `stop_during_the_pace_wait_returns_quickly_without_sending`.
- `default_retry_waits_are_cancelable`.

---

## 18. Image generation (Responses hosted tool)

### PRV-069 Image generation contract
**Rule:** Image generation is available only on the Responses protocol. On Chat the call fails immediately with `image_unsupported` and sends no request. The request:
- body: `{model, input:[{role:user, content:[{type:input_text, text}]}], store:false, tools:[{type:"image_generation", size, background, quality, output_format}], tool_choice:{type:"image_generation"}}`
- no reasoning and no stream
- timeout `max(timeout, 300 s)`
- `background:transparent` combined with JPEG is sent as PNG

Response handling:
- Read the first item of type `image_generation_call` (OpenAI/Azure), then `openrouter:image_generation`, skipping items with status `failed`.
- `result` may be raw base64 or a data URL. `imageUrl` is accepted only as a data URL. Never download a URL.
- Format resolution order: `output_format`, then the data-URL MIME, then the requested format.
- `completed` with no readable image → `image_unreadable`. It is **not retried**, because the generation may have been billed.
- A 400 that refuses the tool's capability becomes `image_unsupported` (also not retried). It must mention `image_generation` in `error.message` or `param` ∈ {`tools[0].type`, `tools`, `tool_choice`}, and contain one of: `not supported`, `unsupported`, `not enabled`, `not available`, `does not support`.
- Option errors (`tools[0].size` and the like), value codes not on the tool param, and moderation codes (`moderation_blocked`, `content_policy_violation`, `content_filter`) stay plain HTTP 400.
- HTTP errors carry only the status and the sanitized code.
- The pace estimate is prompt/4 + 1500.

**Source:** `LC/image.rs:1-30`, `LC/image.rs:175-436`.
**Scenarios:** `LC/image_tests.rs` (refusal vs option and moderation errors, OpenRouter data URL, transparent JPEG → PNG).

---

## 19. Model discovery

### PRV-070 Model lists feed output limits
**Rule:**
- **OpenAI-compatible:** `GET {base}/models` with the same auth, no redirects, the body cap and a timeout.
- **Anthropic:** `GET /v1/models?limit=1000`, following `has_more` with `after_id` (falling back to the last id).
  - Read `max_tokens`, `max_input_tokens` and `capabilities.{thinking, image_input}.supported`.
- **Gemini:** `GET /v1beta/models?pageSize=1000`, following `nextPageToken`.
  - Keep only models with `generateContent` that are not media families (image, voice, music, audio, transcription).
  - Strip the `models/` prefix.
  - Read `outputTokenLimit` and `inputTokenLimit`.
- **Paging:** at most 20 pages, and cursors are URL-encoded.
- **Limits:** store output limits per (endpoint, model) for `max_tokens` (PRV-038) and input windows for context budgeting.
- **Validation:** model ids and display names containing control chars, URLs or the key are rejected.
- **Failures:** they map to fixed codes. A Gemini 400 with `API_KEY_INVALID` or "API key not valid" is a rejected key.

**Source:** `src/server/models_native.rs:1-230`; `LC:1243-1258`; spec 006.
**Scenarios:**
- `get_json_uses_bearer_and_parses_body`.
- `get_json_body_over_limit_is_parse_error`.
- `get_json_silent_server_times_out`.
- `known_max_tokens_from_the_models_list_is_used`.

---

## 20. Failure evidence (diagnostics)

### PRV-071 Structured evidence for the final failure
**Rule:** For each call, keep a per-task trace with:
- retry count
- relax steps applied
- the request id from `x-request-id`, `request-id`, `apim-request-id` or `x-goog-request-id`
- the last HTTP error's evidence: status, `error.type` (or `status`), `error.code` (sanitized), `error.param` and `request_id` (safe label `[A-Za-z0-9_.:/\[\]-]`, at most 100 chars), and the provider message redacted, flattened to one line and capped at 600 chars

The provider message is for the persistent project log only, never the UI. The final failure is categorized as one of auth, billing, quota, rate, bad_request, context_overflow, server or transport:
1. Structured codes are checked before the status (a 400 can be billing).
2. Code substring families, in order: billing/payment/credit/spend_limit → billing; context_length/context_window/too_many_tokens/request_too_large → overflow; rate_limit/throttl/resource_exhausted → rate; quota/usage_limit → quota; auth/api_key/permission/forbidden → auth; overloaded/server_error/unavailable/timeout → server; invalid/bad_request/not_found/unsupported → bad_request.
3. Status fallback: 401/403 auth, 402 billing, 408 transport, 413 overflow, 429 rate, other 4xx bad_request, 5xx server.

**Source:** `LC/evidence.rs:1-340`.
**Scenarios:** `LC/evidence.rs` unit tests; `src/server/provider_errors.rs` (a `max_tokens` param row).

### PRV-072 Finish-reason normalization
**Rule:** Normalize provider stop reasons as follows:
- `stop`, `end_turn`, `stop_sequence`, `completed` → `stop`
- `length`, `max_tokens`, `max_output_tokens`, `model_context_window_exceeded` → `length`
- `tool_calls`, `tool_use`, `function_call` → `tool_calls`
- anything else → a sanitized `[a-z0-9_]{1,40}`, or none

**Source:** `LC/evidence.rs:250-275`.
**Scenarios:** `LC/evidence.rs` tests on `finish_label`.

### PRV-073 Failure classification never depends on model names
**Rule:** Classification (limits, categories, throttle) MUST use only HTTP status and structured `error.type`/`error.code`, plus, where explicitly listed, `error.message` substrings scoped to the connection kind. Model ids and free body text MUST NOT be used.
**Source:** `LC/evidence.rs:1-12`; `LC/limit.rs:9-23`.
**Scenarios:** `plain_400_mentioning_credit_outside_the_message_is_not_a_limit`.

---

## Open questions / re-verify against current provider docs

1. **Anthropic API version and features.** Check `anthropic-version: 2023-06-01`; `thinking.type:"adaptive"` + `output_config.effort`; `display:"summarized"`; the `web_search_20260209` vs `web_search_20250305` tool versions and their code-execution coupling; `pause_turn` semantics; the 4-breakpoint `cache_control` limit; and the default 5-minute cache TTL. (Nants never used the 1-hour TTL.)
2. **Anthropic usage fields.** Nants reads `output_tokens_details.thinking_tokens` with a `reasoning_tokens` fallback. Confirm the current name, and whether thinking is already inside `output_tokens`.
3. **Anthropic rate-limit headers.** Check the `anthropic-ratelimit-*` header names, especially `output-tokens-limit` and the `tokens-*` vs `input-tokens-*` precedence, and the spend-limit and credit error message wording. Message matching is fragile and should be replaced by structured codes if any exist now.
4. **Gemini Interactions API** (GA June 2026 per spec 132). Check:
   - the endpoint path `/v1beta/interactions`
   - step and event names (`step.start`, `step.delta`, `step.stop`, `interaction.completed`, `event_type`)
   - the `thought_signature` delta, the `skip_thought_signature_validator` bypass and the `thinking_summaries` field
   - usage field names (`total_*`) and whether `total_output_tokens` still excludes thought tokens
   - the `quota_exceeded` code and `retry_delay` location
5. **Gemini thinking levels.** Some models reject some levels (`MINIMAL` was seen). Re-check which `thinking_level` values the current models accept, and whether a `max_uses` equivalent for `google_search` now exists.
6. **OpenAI Responses.**
   - Check that `web_search_call` items are still rejected on resend with `store:false`.
   - Check that `text.format: json_object` still requires "json" in `input` (and not in `instructions`).
   - Check the `reasoning.summary:"auto"` acceptance, the `prompt_cache_key` support and its length limit (Nants used 64), and whether `include:["reasoning.encrypted_content"]` is now required for stateless reasoning resend. Nants relied on it being returned by default.
7. **OpenAI Chat.** Check `stream_options.include_usage`, and the reasoning delta field names on compatible servers (`reasoning_content` vs `reasoning`). Check also whether newer models still forbid tools combined with `reasoning_effort` on Chat (spec 007 says Responses is required for some of them).
8. **Throttle code list and billing codes.** Re-verify against current OpenAI, Azure, xAI and OpenRouter error codes. Azure Foundry signalled capacity by HTTP 200 + `response.failed`/`no_capacity`.
9. **Image generation.** Check the `image_generation` tool parameters (`size` values 1024x1024, 1536x1024, 1024x1536, auto) and the OpenRouter `openrouter:image_generation` item shape.
10. **Numbers to re-tune for Kodemancer.**
    - 120 s idle and 30 min total stream cap
    - 16 MiB body cap
    - retry schedules 2/8/30 and 5/15/30/60/60/60
    - Retry-After caps of 60 s and 120 s
    - pacing: 70%, +25% every 5 min, 60 s wait cap
    - 32k default `max_tokens`
    - 1500 tokens per image estimate

    These are Nants defaults, not provider facts.
11. **Context-overflow phrase list** (PRV-027). Re-collect current phrases per provider, especially Gemini; the Gemini overflow was never provoked live.
