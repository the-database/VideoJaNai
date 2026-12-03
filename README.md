
# <img src="logo.png" width="24"></img> VideoJaNai
[![Discord](https://img.shields.io/discord/1121653618173546546?label=Discord&logo=Discord&logoColor=white)](https://discord.gg/EeFfZUBvxj)
## Overview
VideoJaNai (previously called AnimeJaNaiConverterGui) provides a Windows and Linux GUI for upscaling videos with ONNX models, including temporal (multi-frame) models, and frame interpolation with RIFE. Upscaling runs entirely on the GPU, with CUDA on NVIDIA GPUs (GeForce RTX 20 / GTX 16 series and newer) or, on Windows, DirectML for AMD and Intel GPUs and older NVIDIA GPUs, through the [AnimeJaNai inference engine](https://github.com/the-database/animejanai-inference), the same engine that powers [mpv-AnimeJaNai](https://github.com/the-database/mpv-AnimeJaNai).

On NVIDIA GPUs the **CUDA** backend runs each model on built-in CUDA kernels where it can (GeForce RTX 30 series and newer), and on TensorRT engines otherwise. TensorRT is a component. On RTX 30 and newer GPUs it's optional and off by default: the built-in kernels run every default model, and TensorRT is only needed for custom models they can't run (without it such a model fails with a message saying so). Tick it in the installer or install it from App Settings > Components if you need it; an install that already has it keeps it. RTX 20 / GTX 16 series GPUs need TensorRT for CUDA, so it's installed by default there; without it they upscale on DirectML (Windows). On Linux, `./install.sh --tensorrt` installs TensorRT and `./install.sh --no-tensorrt` leaves it out, and the AppImage takes the same flags.

On Windows, CUDA's engine fallback is **TensorRT-RTX** by default on GeForce RTX 20 / GTX 16 series and newer, which builds its engines in seconds instead of minutes. Its component (about 230 MB installed) is installed with TensorRT for those GPUs; on other NVIDIA GPUs it's optional, from App Settings > Components. TensorRT-RTX output is equivalent to TensorRT's but not bit-identical, and if it can't start or can't build an engine, VideoJaNai falls back to TensorRT automatically and shows a warning in the status bar (and in the preview). To choose yourself, pick CUDA or DirectML under Backend in App Settings, and Auto, TensorRT or TensorRT-RTX under Engine fallback.

The portable Windows package keeps the TensorRT runtime inside its own folder, so you can move the folder or copy it to another PC and it keeps working. The installed version keeps it in a folder shared with the other JaNai apps. You can change where it goes in App Settings > Storage.

On a PC with more than one GPU the backend can use, App Settings also has a GPU choice. Auto runs DirectML on the GPU Windows ranks for high performance and CUDA on the NVIDIA GPU CUDA lists first (usually the most powerful); pick a GPU there if Auto chooses the wrong one. Integrated graphics are listed last and marked, and picking them shows a warning, since they upscale much slower than a graphics card. On Auto, the TensorRT components are installed for every NVIDIA GPU in the PC; with a GPU picked, only that GPU's are recommended (none on DirectML), and components you remove for other GPUs stay removed.

### Linux
Download either the AppImage or the `linux-x64.tar.zst` from the [latest release](https://github.com/the-database/VideoJaNai/releases/latest). An NVIDIA GeForce RTX 20 / GTX 16 series or newer GPU and its driver are required.
- **AppImage**: make it executable and run it. Run it once with `--install` to add a menu entry. The TensorRT kernels for your GPU and the RIFE models download on first launch into `~/.local/share/VideoJaNai`.
- **Tarball**: extract it anywhere and run `./install.sh` from inside the extracted folder. This adds a menu entry and installs the components for your GPU. The folder stays in place and updates itself in-app.

### Command line
`videojanai` upscales from the command line, with the same engine, components and settings as the GUI. Download `videojanai-windows-x64.zip` or `videojanai-linux-x64.tar.zst` from the [latest release](https://github.com/the-database/VideoJaNai/releases/latest), unpack it anywhere, run `videojanai setup` once, then `videojanai <video>`. See [its README](VideoJaNai.Cli/README.md) for everything else.

<img width="1908" height="1019" alt="image" src="https://github.com/user-attachments/assets/5592bbed-b0af-4624-9d87-1f4081458ad7" />




## Resources
- [OpenModelDB](https://openmodeldb.info/): Repository of AI upscaling models.
- [chaiNNer](https://github.com/chaiNNer-org/chaiNNer): General purpose tool for AI upscaling, which can be used to convert PyTorch (*.pth) models to ONNX models. 

## Related Projects
- [mpv-AnimeJaNai](https://github.com/the-database/mpv-AnimeJaNai): Real-time anime upscaling in mpv
- [MangaJaNai GUI](https://github.com/the-database/MangaJaNaiGUI): Upscale manga and images
- [yosh](https://github.com/the-database/yosh): Fast manga, comic and image reader
- [traiNNer-redux](https://github.com/the-database/traiNNer-redux): Train your own upscaling models

## Acknowledgments 
- [MPV_lazy](https://github.com/hooke007/MPV_lazy) 
- [vs-mlrt](https://github.com/AmusementClub/vs-mlrt)
- [vs_temporalfix](https://github.com/pifroggi/vs_temporalfix): the temporal fix models (Apache-2.0)
