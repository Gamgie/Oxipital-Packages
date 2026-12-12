# Oxipital Live checks outside Unity

Folder ignored by Unity (`~`). Compiles the package against minimal functional stand-ins for the UnityEngine API
(`stubs/`), runs it on a fake scene (`harness/`) and drives it with a WebSocket client (`node/client.mjs`, Node 22+).

```sh
cd harness && dotnet build && dotnet bin/Debug/net8.0/harness.dll &   # prints ALLOC: bytes/frame after 5 s
node ../node/client.mjs                                                # protocol checks, PASS / FAIL
node ../node/page.cjs                                                  # test page in Chromium (Playwright)
```

The stubs only cover what the package uses: a real check still happens in the Unity Editor.
