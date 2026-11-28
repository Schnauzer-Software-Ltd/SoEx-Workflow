# Contributing

Code in this repository is developed with AI assistance (Anthropic Claude); see
[AI-PROVENANCE.md](AI-PROVENANCE.md).

Two rules keep this repository releasable:

- It must build from public package sources alone (no dependency on any private
  repository). The one local feed, `eng/local-feed`, holds packages that
  `eng/json-everything/build.sh` builds from public source. Run that script one time
  in each clone, before the first restore.
- Do not add code copied from the SoEx core repository. Integrate against SoEx's
  published packages.
