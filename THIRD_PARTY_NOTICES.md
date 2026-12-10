# Third-party notices

Sequence packages FFmpeg from the Gyan Windows builds for media compatibility. FFmpeg is licensed under the GNU Lesser General Public License 2.1 or later, with optional components covered by the GNU General Public License 2 or later. Source and license information are available at <https://ffmpeg.org/legal.html> and <https://www.gyan.dev/ffmpeg/builds/>.

Video preview uses a modified copy of FlyleafLib by SuRGeoNix, licensed under the GNU Lesser General Public License 3.0 or later. The modified source is in `third_party/FlyleafLib` in the Sequence repository, `FORK.md` there lists the changes, and the original is at <https://github.com/SuRGeoNix/Flyleaf>.

FlyleafLib loads the LGPL shared FFmpeg libraries in the `FFmpeg` folder, built by SuRGeoNix from <https://github.com/SuRGeoNix/FFmpeg>. Their license is in `FFmpeg/LICENSE.txt`. You can replace those DLLs with your own compatible build.

Flyleaf.FFmpeg.ABI and the Vortice libraries are licensed under the MIT License.
