# How fast the AI model answers

A trial, not a part of the app. It asks Phi-3.5-mini about eight invented payments, with the app's own prompt, in five ways:

1. as the app does it today (Foundry Local 1.2.4, on the graphics chip)
2. with version 2 of Foundry Local, reading the whole prompt each time
3. with version 2, reading the fixed part of the prompt (instructions, categories, shop words) once
4. and 5. the same two on the NPU, where there is one

From the repository's folder on a PC with Arm64 (`win-x64` on any other):

```powershell
dotnet run -c Release -r win-arm64 --project tools\AiSpeedTest
```

It uses none of the app's data, and downloads everything to `%LOCALAPPDATA%\Offworld Budget speed test`, 4 to 7 GB. Delete that folder
afterwards. A way that doesn't work is reported as failed, and the others go on. Where the graphics
card can't run the model, the first three use the processor's version, which is slow and another download.

"Right" is only a rough check on easy payments. Before the app is changed, the suggestions have to be measured on a real month.
