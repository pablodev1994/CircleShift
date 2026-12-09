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
  capped at 1. When embeddings arrive this component becomes semantic
  compatibility; the keyword version stays as the fallback and the baseline
  for evaluation.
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

Matches are computed on request. A `match_candidates` cache, and the
per-model vector store with content hashes, come with the embedding adapter;
they will only ever be caches — eligibility is always re-applied when reading.

## Consequences

- Blocking someone, hiding a profile or removing a shared language removes
  matches immediately, because nothing is cached.
- Two members in different categories never match, even if their words
  overlap. That keeps suggestions predictable; semantic matching can widen
  retrieval later behind the same filters.
- The keyword baseline is cheap and fully explainable, which makes it a fair
  yardstick for any model that replaces the compatibility component.
