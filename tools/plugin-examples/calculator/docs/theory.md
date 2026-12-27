# How the match works

Call the smaller resistance `Rlo` and the larger `Rhi`. One L-network joins them with a loaded Q of

```
Q = sqrt(Rhi / Rlo - 1)
```

The series element's reactance is `Q * Rlo`, and the shunt element's is `Rhi / Q`.

## Limits

- The match is exact at one frequency. Its bandwidth is about the frequency divided by Q.
- Above a Q of 10, element tolerances move the match noticeably, and the panel says so.
- Above a Q of 50 there is no answer. Use two networks, one after the other.

> [!NOTE]
> The elements are ideal. Real parts add loss and shift the match.

Back to [using it](index.md#using-it).
