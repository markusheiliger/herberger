# Analytics containers

One folder per analytics container. Each container performs only its assigned job and
communicates with the Platform through the [Staff SDK](../sdk/README.md).

Back to the [Staff README](../README.md).

| Container | Job |
|---|---|
| [detector](detector/README.md) | Object detection |
| [render](render/README.md) | Overlay rendering |

## Per-container structure

Every container folder follows the same structure:

```text
containers/<name>/
├── README.md        # The container's job, inputs and outputs
├── Dockerfile       # Added with the container's first code: the container definition
├── pyproject.toml   # Added with the container's first code: the Python project
└── src/<name>/      # Added with the container's first code: the container's source
```

Today each container folder holds only its README.

Container tests do not go in the container folder. They go in a `<name>` subfolder of each
test kind: `../tests/unit/<name>/`, `../tests/integration/<name>/` and
`../tests/contract/<name>/`.

## Adding a container

1. Choose a lowercase kebab-case name for the container's job, for example `pose-estimator`.
2. Create `containers/<name>/README.md` stating the container's job, inputs and outputs.
3. When adding code, follow the per-container structure above.
4. Put its tests in `<name>` subfolders under [`../tests`](../tests/README.md).
5. Add the container to the table above.

A container that does not fit this structure is an architecture change and needs review
before it is added.
