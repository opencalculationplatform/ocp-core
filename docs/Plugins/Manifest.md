# The plugin manifest, `plugin.json`

Every plugin has a `plugin.json` next to its entry assembly. OCP validates it with
`OCP.Plugin.Runtime.ManifestReader`, which enforces every rule of
[plugin-manifest.schema.json](plugin-manifest.schema.json); point your editor at the schema
with `"$schema"` for completion and checking while you write it.

```json
{
  "$schema": "https://github.com/ocp/plugin-manifest-1.schema.json",
  "manifestVersion": 1,
  "id": "com.contoso.hvac",
  "name": "Contoso HVAC",
  "version": "1.2.0",
  "description": "Duct sizing and pressure drop to EN 1505 and EN 1506.",
  "publisher": { "name": "Contoso", "url": "https://contoso.example" },
  "license": "MIT",
  "homepage": "https://contoso.example/ocp-hvac",
  "apiVersion": "1.0",
  "entry": { "assembly": "Contoso.Hvac.dll", "type": "Contoso.Hvac.HvacPlugin" },
  "dependencies": [ { "id": "ocp.structural-engineering", "version": "^0.1.0" } ],
  "permissions": [],
  "categories": [ "Mechanical Engineering" ],
  "edition": "community"
}
```

| Field | Required | Rules |
|---|---|---|
| `manifestVersion` | yes | `1` |
| `id` | yes | 3–64 characters, lower-case letters and digits in words separated by `.` or `-`. **Saved in every worksheet that uses the plugin's components: never change it.** Use a reverse domain you control. |
| `name` | yes | ≤ 80 characters, shown to users |
| `version` | yes | Semantic version, e.g. `1.2.0`, `2.0.0-beta.1` |
| `description` | yes | ≤ 1000 characters |
| `publisher.name` | yes | ≤ 100 characters; `publisher.url` optional, http(s) |
| `apiVersion` | yes | `major.minor` of the plugin API built against; see [ApiVersioning.md](ApiVersioning.md) |
| `entry.assembly` | yes | File name of a `.dll` in the plugin's folder, no path |
| `entry.type` | yes | Full name of a public class implementing `IOcpPlugin` with a public parameterless constructor |
| `dependencies` | no | `{ id, version }` with `1.2.0`, `>=1.2.0` or `^1.2.0`; not the plugin itself; no duplicates |
| `permissions` | no | `filesystem.read`, `filesystem.write`, `network`, `process` — declared, shown to the user, **not enforced** |
| `categories` | no | ≤ 50 strings |
| `edition` | no | `community` (default), `premium`, `enterprise` — for a future licensing policy |
| `license`, `homepage` | no | SPDX expression; http(s) address |

A manifest that breaks any rule is listed in the Plugin Manager as **Invalid manifest** with
every problem found, and the plugin is not loaded.
