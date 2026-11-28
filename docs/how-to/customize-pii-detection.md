> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# How to customize PII detection

The journal keeps some values in clear text. A guard scans these values for subject ids. The guarded
values are:

- the instance id
- the event name of each branch of a portable wait, and the event name of a raise through the workflow
  utility
- the raise id of a raise through the workflow utility, and the raise id at a gateway that has a
  `GatewaySealGuard`
- the workflow result, and a native business result
- the exception text that the journal or the held log keeps for a failed step

If a name, a raise id, or a result contains a subject id, the guard rejects it. If exception text
contains a subject id, the framework withholds that text. The default guard is a substring scan for the
subject ids that SoEx governs. Thus it finds known subjects only. This guide makes the guard stricter.

The guard scans only the values in the list above. These values are outside the guard:

- timers. A portable timer has a duration and no name.
- the event names that a native flow waits on through the runtime API
- an event name that you pass directly to `IWorkflowGateway.RaiseEventAsync`

Keep these values PII-free.

> [!WARNING]
> Keep PII out of names and results when you design them. The guard is a last check only. Derive ids
> with [`DeterministicInstanceId`](trigger-flows-from-outside.md). Name events by kind. In
> `OnRetaining`, write the PII that you must keep to your store. See
> [crypto-shred and erasure](../explanation/crypto-shred-and-erasure.md#what-is-sealed-vs-guarded).

## Add a stricter matcher

An `ISubjectMatcher` does the detection. You can replace it. A replacement matcher can find more than the
known subject ids. Examples:

- a regex for email addresses, phone numbers, or Luhn-valid card numbers
- an NER model
- a denylist

`ISubjectMatcher` has two overloads: a string form and a UTF-8 byte form. The framework scans names and
exception text in string form. It scans a serialized result in byte form. Then it decodes the result,
undoes JSON `\uXXXX` escapes, normalizes the Unicode, and scans that text in string form also.

1. Write a class that implements `ISubjectMatcher`.
2. Implement the string overload with your rule.
3. Implement the byte overload.

   The byte overload can decode the bytes and call the string overload.

```csharp
sealed class RegexSubjectMatcher : ISubjectMatcher
{
    static readonly Regex Email = new(@"[^@\s]+@[^@\s]+\.[^@\s]+", RegexOptions.Compiled);

    // return true if `text` carries something that must never be journaled in clear
    public bool ContainsSubject(string text, IReadOnlyList<string> knownSubjectIds) =>
        knownSubjectIds.Any(id => id.Length > 0 && text.Contains(id, StringComparison.OrdinalIgnoreCase))
        || Email.IsMatch(text);

    public bool ContainsSubject(ReadOnlySpan<byte> utf8Text, IReadOnlyList<string> knownSubjectIds) =>
        ContainsSubject(Encoding.UTF8.GetString(utf8Text), knownSubjectIds);
}
```

4. Pass the matcher as `subjectMatcher` when you build the governed step.

```csharp
var step = new GovernedStep<IOnboardManager>(endpoint, serializer, idem, keys, index,
    subjectMatcher: new RegexSubjectMatcher());
```

The guard now rejects an instance id, an event name, or a result that matches your rule. This rule
applies on the portable driver and on the shared native dispatch path. It also applies to the exception
text of a failed step that the journal keeps.

5. Pass the same matcher as `matcher` to `GatewaySealGuard`.

   `GatewaySealGuard` scans the raise id. If you pass no matcher, it uses the default substring matcher.

Some guards always use the default substring matcher. A custom matcher does not change them:

- The workflow utility scans the instance id at start, and the event name and the raise id of a raise.
- `GovernedTermination` and the workflow utility scan the error text of the held log. The
  `TerminationCoordinator` that each one creates has no matcher. Only a `TerminationCoordinator` that you
  create yourself takes a `matcher`.

## Reference

- [The governed core](../reference/governed-core.md) shows where to wire `ISubjectMatcher`.
- [Crypto-shred and erasure](../explanation/crypto-shred-and-erasure.md) tells what is sealed and what
  is guarded. It also gives the reason that the framework only guards the result.
