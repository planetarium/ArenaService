[![Discord](https://img.shields.io/discord/928926944937013338.svg?color=7289da&logo=discord&logoColor=white)][Discord]


[Discord]: https://planetarium.dev/discord

> [!TIP]
> If you're new to Nine Chronicles, check out our **Developer Portal**!
>
> https://nine-chronicles.dev/

# What is Arena Service?

Arena Service has evolved from its original design, as outlined in [NCIP-25](https://github.com/planetarium/NCIPs/pull/25/files). Instead of being managed directly on the Nine Chronicles blockchain via state, it now operates as an independent service.

While battle results must still be verified on-chain, all other aspects, such as ticketing and season management, are handled off-chain for improved flexibility and efficiency.

This service is designed to be **open and deployable** by anyone. If you're interested in running your own Arena Service, please refer to the [Operation Guide](https://github.com/planetarium/ArenaService/wiki/Operation).

# How It Works
https://github.com/planetarium/ArenaService/wiki

# API Access

Arena Service is deployed on the following domains:

https://{network}-arena.9c.gg/swagger/index.html
(e.g., https://odin-arena.9c.gg/swagger/index.html)

While it is recommended to interact with the service via a client, Swagger UI is available for convenience.
Outside the Development environment Swagger is off unless `Swagger__Enabled=true` is set.

# Operator Ban List

Operators can keep agents and avatars out of the arena. Banning an agent bans its three avatar slots. A banned party is refused by the API (403 `BANNED`), its battles are not scored, and it is left out of rankings, available opponents, the leaderboard and the settlement CSVs.

The ban list in force is the union of two sources, which arena service and the back office both read:

- **Settings** (read only at runtime): `ArenaBan__AgentAddresses` and `ArenaBan__AvatarAddresses`, each a comma separated list or a configuration array (`ArenaBan__AgentAddresses__0`, ...). Case and a `0x` prefix do not matter; an entry that is not an address stops the service at startup. Changing them needs a restart.
- **Database** (`arena_bans` table): managed through the back office API below, no restart needed. Each process keeps an in-memory copy and reads the table again every `ArenaBan__RefreshSeconds` (default `60`). If a read fails, the last list is kept. Arena service removes newly banned avatars from the Redis rankings after the refresh that finds them.

Back office API (API key in the `X-API-Key` header):

| Method | Path | Body | Result |
| --- | --- | --- | --- |
| `GET` | `/api/ban-list` | | `agentAddresses`, `avatarAddresses` (both sources), `entries` (kind, address, `sources`: `config` / `db`, reason, createdBy, createdAt), `refreshedAt` |
| `POST` | `/api/ban-list` | `{ "agentAddresses": [...], "avatarAddresses": [...], "reason": "...", "createdBy": "..." }` | `added`, `skipped` (already banned or listed twice), per kind |
| `POST` | `/api/ban-list/remove` | `{ "agentAddresses": [...], "avatarAddresses": [...], "removedBy": "..." }` | `removed`, `notBanned`, and the addresses that are banned by the settings (`configAgentAddresses`, `configAvatarAddresses`), which the API cannot lift |

Up to 10,000 addresses can be sent at once. If any entry is not an address, nothing is changed and the response lists the invalid entries. Lifting a ban keeps its row (`removed_at`, `removed_by`); banning the address again reactivates it with the new reason and author.

- `createdBy` / `removedBy` are free text supplied by the caller (all callers share the API key), kept as a note of who asked.
- Lifting a ban does not put the avatar back into the rankings it was removed from: it ranks again from its next battle, or when the ranking cache is rebuilt from the back office.
- The `arena_bans` table comes with a migration. The API applies pending migrations itself when it starts (see *Database migrations* below).

# Contribution

We welcome contributions to **Arena Service**! 🎉  
Check out the **[Contributor Guide](CONTRIBUTING.md)** for guidelines on how to get involved.

If you have **suggestions or feedback**, please visit our [Discussions](https://github.com/planetarium/ArenaService/discussions) section.


# License

Arena Service is licensed under **AGPL-3.0**. However, the **logo** and other branding elements are not covered under AGPL-3.0, as they are Planetarium's assets.

## Database migrations

The API (`ArenaService`) applies pending EF Core migrations when it starts, before its background workers run.
The work is done under a PostgreSQL advisory lock, so pods that start together apply each migration once (a pod
waits up to 15 minutes for another pod's migration; each migration command may run up to 10 minutes). A failed
migration stops the new pod from starting; give the deployment a readiness probe on `/ping` so that a rolling
update keeps the old pods serving meanwhile. Because old pods and the back office keep running against the new
schema, and rolling back an image does not roll back the schema, migrations must stay backwards compatible
(add, don't drop or rename). The API now needs the database to start. The back office shares the database and
never migrates.

Set `Database__MigrateOnStartup=false` to turn this off (for example when a migration must be applied by hand
first, such as a long-running change on a large table), and apply it with
`dotnet ef database update --project ArenaService.Shared --startup-project ArenaService`.

