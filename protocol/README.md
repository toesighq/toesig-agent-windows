# The wire protocol

- [`schema.json`](schema.json) is the JSON Schema of every message the agent and the Toesig server exchange, with the
  binary frame's constants under `$frame`. It is generated from the server's protocol package, which is not public, and
  it is the only part of that package this repository carries.
- [`VERSION`](VERSION) is the protocol version the schema was copied at.

Neither file is edited by hand. Both are replaced together when the protocol changes.
