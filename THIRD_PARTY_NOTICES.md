# Third-party notices

Sequence packages FFmpeg from the Gyan Windows builds for media compatibility. FFmpeg is licensed under the GNU Lesser General Public License 2.1 or later, with optional components covered by the GNU General Public License 2 or later. Source and license information are available at <https://ffmpeg.org/legal.html> and <https://www.gyan.dev/ffmpeg/builds/>.

The video engine loads the LGPL shared FFmpeg libraries in the `FFmpeg` folder, built by SuRGeoNix from <https://github.com/SuRGeoNix/FFmpeg>. Their license is in `FFmpeg/LICENSE.txt`. You can replace those DLLs with your own compatible build.

Flyleaf.FFmpeg.ABI and the Vortice libraries, including Vortice.XAudio2 for sound output, are licensed under the MIT License.

The C# scripting host uses Roslyn (Microsoft.CodeAnalysis.CSharp.Scripting), licensed under the MIT License.

Speech transcription uses whisper.cpp and its Whisper models, both under the MIT License. They aren't shipped with Sequence: the first transcription downloads them from <https://github.com/ggml-org/whisper.cpp> and <https://huggingface.co/ggerganov/whisper.cpp> and checks each file against a fixed SHA-256 hash before using it.

Voice isolation runs FFmpeg's `arnndn` filter with `rnnoise-sh.rnnn`, the "somnolent-hogwash" speech model from <https://github.com/GregorR/rnnoise-models>, whose authors state the models aren't creative work and so aren't subject to copyright. It ships in the `Models` folder unchanged.

Sequence hosts VST3 plugins without any of Steinberg's SDK code. VST is a registered trademark of Steinberg Media Technologies GmbH.
