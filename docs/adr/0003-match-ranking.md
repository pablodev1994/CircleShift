# ADR 0003: Match eligibility and ranking

- **Status:** Accepted
- **Date:** 2026-12-09

## Context

Members should find others whose offers and requests complement theirs,
with reasons they can read. The plan calls for embeddings and pgvector later,
but the rules about *who* may be suggested must not depend on a model, and
any model needs a simple baseline to be measured against. The community rules
also require that blocks, hidden profiles and privacy choices hold everywhere,
including recommendations.

## Decision

### 1. Matches start from one of your published posts

`GET /api/v1/matches?postId=&limit=` takes one of the caller's own published
posts (anyone else's post is `404 matches.post_not_found`, a draft or
archived post `409 matches.post_not_published`). A request is matched with
offers and an offer with requests. `limit` is 1–20 (default 10).

### 2. Hard filters come first and are never scored

A candidate is another member's **published** post of the opposite kind
whose skill is in the **same catalog category** as yours, and:

| Filter | Where it runs |
|---|---|
| author is not you | database query |
| author's profile is not hidden | database query |
| no block in either direction | database query |
| if both of you list languages, at least one is shared | after loading the bounded candidate set |

At most 200 candidates are loaded (same skill first, then newest), so ranking
cost stays flat as the board grows. Only candidates that passed every filter
are counted (`eligible`) and scored; a score can only reorder them, never add
or remove one.

### 3. Score

Every component is normalized to [0, 1]; the score is

`score = 0.55 × compatibility + 0.25 × reciprocal + 0.20 × availability`

rounded to four decimals.

- **Compatibility** (keyword baseline `keyword-v1`): 0.6 for the same catalog
  skill or 0.2 for another skill in the category, plus 0.4 × the Jaccard index
  of the two posts' keywords (title and description, lower-cased, accents
  removed, words of 3+ characters, a short list of filler words dropped),
  capped at 1. When both posts have a stored vector of their current text
  under the configured embedding model, the Jaccard index is replaced by the
  cosine similarity of the two vectors (negative values count as 0); see
  section 6. The keyword version stays as the per-pair fallback and the
  baseline for evaluation.
- **Reciprocal** (0 or 1): the candidate's author has a published post asking
  for (or offering) a skill that you offer (or ask for) on one of yours.
- **Availability**: minutes where both weekly availabilities overlap in the
  next 14 days, divided by three sessions' worth of your post's session
  length, capped at 1. 0 when either side has no week set. Slots are still
  checked again when a session is booked.

Ties are ordered by newest publication, then post id, so the same data always
gives the same order.

The weights are starting hypotheses, not validated rankings. They will be
checked against a labelled evaluation set (Recall@5 against this keyword
baseline, and a zero count of ineligible suggestions) before anyone relies on
them.

### 4. Reasons, not private signals

Each match lists reason codes in a fixed order — `same_skill`,
`related_skill`, `shared_keywords` (up to five words from the public post
text), `reciprocal_skill`, `availability_overlap`, `shared_language` — and the
response carries a disclaimer: *Suggested match, availability not yet
confirmed*. Reasons only name what both members can already see (public post
text, catalog skills, profile languages). Availability is reported as "your
times overlap" without hours. Nothing is inferred about protected
characteristics, and nothing ranks by demographics.

### 5. No stored match cache yet

Matches are computed on request. A `match_candidates` cache would only ever be
a cache — eligibility is always re-applied when reading.

### 6. Embeddings (addendum, session 5)

- **Provider port.** `IEmbeddingProvider` (`ModelVersion`, `EmbedAsync`) has
  two adapters, chosen by the `Embeddings` settings: the deterministic
  `mock-hash-v1@<dims>` (default; hashed keywords and five-letter prefixes,
  unit length — no meaning, it lets the pipeline run offline and in CI) and
  `http:<model>@<dims>`, any OpenAI-compatible `POST /embeddings` endpoint,
  local (Ollama, llama.cpp, vLLM) or hosted. The HTTP adapter has a timeout,
  checks every answer (one finite vector of the configured length per text,
  matched by `index`), maps failures to short codes (`timeout`,
  `unreachable`, `http_error`, `quota_exceeded`, `invalid_output`) and never
  logs request or response bodies. A per-UTC-day text budget
  (`DailyTextLimit`, default 2,000) is checked before each call.
- **What is embedded.** Only the post's public title and description
  (`EmbeddingText.ForPost`: trimmed, NFC, `\n` line endings). Profiles,
  languages, availability and blocks are never sent to a model.
- **Storage.** `post_embeddings` keeps one vector per post and model version
  with the SHA-256 of the text it was made from. Vectors are `real[]` and
  compared in .NET over the bounded candidate set (≤ 200 posts after the hard
  filters), which needs no database extension. A pgvector column with an ANN
  index is only worth adding when retrieval itself becomes semantic (beyond
  the same-category filter); the content hash and model version carry over.
- **Outbox and worker.** Publishing, editing a published post and archiving
  write an `embedding_jobs` row in the same transaction as the post change
  (at most one pending job per post and text). A background worker in the API
  process (`WorkerIntervalSeconds`, default 10; `reembed` CLI for backfills)
  claims due jobs with `FOR UPDATE SKIP LOCKED` and a lease, then embeds
  outside the transaction: jobs for older text are skipped, a vector already
  made from the same text is reused, archived posts lose their vectors.
  Model failures retry with backoff (30 s doubling, ≤ 1 h) and give up after
  `MaxAttempts`, storing only the error code.
- **Reading.** A match request never calls the model. It uses a vector only
  if its model version is the configured one and its hash matches the
  post's current text; otherwise that pair falls back to keywords. Each item
  reports `similaritySource` (`embedding` or `keyword`); `modelVersion` is
  `semantic-v1+<embedding model>` when any item used vectors, else
  `keyword-v1`, and `embeddingModel` names the configured vector space. A
  model outage, a stale vector or a model switch can only change how text is
  compared — never who is eligible, and never the reasons, which still name
  only keywords both posts contain.

### 7. AI labels, compare drawer and ranking feedback (addendum, session 5)

- **Labels.** In the web app a suggestion whose text was compared with
  vectors (`similaritySource = embedding`) carries an "AI-assisted
  suggestion" label; keyword-only suggestions carry none. The compare drawer
  names the embedding model and says that eligibility came from the rules,
  not the model.
- **Compare drawer.** Both posts side by side (public fields only) and the
  score factor by factor — component, weight and weight × component — so the
  rows add up to the shown score. Availability stays a 0–100 % share without
  times.
- **Feedback.** `PUT /api/v1/matches/{postId}/feedback/{candidatePostId}`
  stores `helpful` or `not_relevant` with an optional reason from a closed
  list (`wrong_skill`, `wrong_level`, `times_dont_fit`, `already_in_touch`,
  `other`) — no free text, so nothing personal is collected.
  `match_feedback` keeps one row per member, own post and suggested post
  with the ranking version used for that item (`semantic-v1+<model>` or
  `keyword-v1`), its score and its 1-based rank among all eligible
  candidates; repeating the same verdict keeps the first snapshot.
  `DELETE` withdraws it.
- **Feedback can't widen eligibility.** Before storing, the full ranking is
  rebuilt with every hard filter; a post that is not in it (blocked either
  way, hidden author, other category, unknown) answers one 404
  `matches.candidate_not_found`. Feedback is evaluation data for the held-out
  re-evaluation (week 7) and never reorders, rescores or filters the list. A
  member's verdicts are shown back only to them.

## Consequences

- Blocking someone, hiding a profile or removing a shared language removes
  matches immediately, because nothing is cached.
- Two members in different categories never match, even if their words
  overlap. That keeps suggestions predictable; semantic matching can widen
  retrieval later behind the same filters.
- The keyword baseline is cheap and fully explainable, which makes it a fair
  yardstick for any model that replaces the compatibility component.
