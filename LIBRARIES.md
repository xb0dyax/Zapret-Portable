# Компоненты Zapret Portable 1.0.0 для Windows x64

Архив `Library-Sources-v1.0.0.zip` в [выпуске 1.0.0](https://github.com/xb0dyax/Zapret-Portable/releases/tag/v1.0.0) предназначен для изучения и сборки библиотек. Для запуска программы он не нужен. В нём лежат два архива с исходниками, рецепт Cygwin, этот документ, уведомления и тексты лицензий GNU. Лицензия MIT оболочки относится к собственному коду проекта.

## Как проверить происхождение файлов

Основа — [Flowseal 2.0.0](https://github.com/Flowseal/zapret-discord-youtube/tree/7c8937de28e0cf6534e565f2ee3820450018e7f0). Сборка оболочки проверяет 71 файл, включая адаптированные BAT. См. [перечень SHA-256](https://github.com/xb0dyax/Zapret-Portable/blob/v1.0.0/flowseal-files.sha256). Для четырёх двоичных файлов из папки `flowseal/bin` получены те же хеши, что в [перечне zapret2 v1.0.7](https://github.com/bol-van/zapret2/releases/download/v1.0.7/sha256sum.txt) для `windows-x86_64`.

| Файл | SHA-256 |
|---|---|
| winws2.exe | `9f25492575ff7c3f9e0d6211daac85704c309a0ca695423f0276d9ebde3156aa` |
| cygwin1.dll | `103104a52e5293ce418944725df19e2bf81ad9269b9a120d71d39028e821499b` |
| WinDivert.dll | `16abd6a029e65557c6a309bea7b13bf81fff4e193567582e1cddbf6719f323e0` |
| WinDivert64.sys | `8da085332782708d8767bcace5327a6ec7283c17cfb85e40b03cd2323a90ddc2` |

Хеши подтверждают совпадение файлов. Независимая пересборка этих четырёх компонентов с побайтовым сравнением не проводилась.

## Cygwin 3.4.10-1

Путь сборки в DLL содержит `cygwin-3.4.10-1.x86_64`. [Рецепт cygwin.cygport](https://cygwin.com/cgit/cygwin-packages/cygwin/tree/cygwin.cygport?id=0f69725fa2f27510fe5992e852c5a13d4d246e34) указывает на `cygwin-3.4.10-0-g89a1e4a573d4`. В архиве `cygwin-3.4.10-1-source.zip` находится полное дерево [newlib-cygwin](https://github.com/cygwin/cygwin/tree/89a1e4a573d40b233011402f42630b970ff71291) без преобразования окончаний строк. Рецепт взят из репозитория пакетов отдельно, без правок.

Для сборки в Cygwin x86_64 см. список зависимостей BUILD_REQUIRES и функции src_compile и src_install в `cygwin.cygport`. Обычная последовательность с доступом к исходному Git — `cygport cygwin.cygport download prep compile install package`. Для изучения локальной копии распакуйте исходники и смотрите `winsup` и `newlib`. Условия для DLL и исключение для компоновки приведены в `winsup/CYGWIN_LICENSE`, см. также [пояснение проекта](https://cygwin.com/licensing.html). У отдельных частей есть собственные уведомления, включая `COPYING.NEWLIB`.

## WinDivert 2.2.2-A

В комплект включён [архив исходников автора](https://reqrypt.org/download/WinDivert-2.2.2-Source.zip) без изменений, SHA-256 `8e904fbeef2a6180ffc533e9b636afd14282af7510e421a9cb381d978302acd9`. Смотрите README, mingw-build.sh, wddk-build.bat и проекты в dll и sys. Условия распространения — GNU LGPLv3. [Страница проекта](https://reqrypt.org/windivert.html) описывает варианты подписи драйвера.

Использованы файлы x64 из WinDivert-2.2.2-A.zip (SHA-256 `63cb41763bb4b20f600b6de04e991a9c2be73279e317d4d82f237b150c5f3f15`). Драйвер совпадает с файлом автора. Для DLL [сценарий zapret2](https://github.com/bol-van/zapret2/blob/038c97e5819df10f8e8c22a2f1fffe57f2f7379b/.github/workflows/build.yml) применяет после распаковки команду `peflags --dynamicbase=true output/WinDivert.dll` в Cygwin. В сравнении с DLL автора изменены два байта заголовка PE по смещениям 216 и 222 (контрольная сумма и DYNAMIC_BASE). Исходный код библиотеки для этого шага не меняется.

## Движок и встроенные компоненты

Запускается отдельный процесс [winws2.exe](https://github.com/bol-van/zapret2/tree/038c97e5819df10f8e8c22a2f1fffe57f2f7379b/nfq2). В разделе build-windows сценария zapret2 есть параметры компиляции и версия [OpenResty LuaJIT](https://github.com/openresty/luajit2/tree/dcc9c9ee67e1a5d3d636bd7745e95ddb4a1c70bc). Строка LuaJIT 2.1.1756211046 согласуется со временем этого коммита. Версия [zlib 1.3.1](https://github.com/madler/zlib/tree/v1.3.1) определена по строке в EXE. Эти сведения не устанавливают точную ревизию пакета zlib. Уведомления для LuaJIT, Lua, zlib, частей nfq2, xxHash и Cygwin собраны в NOTICE.txt. В приложении они находятся в папке `licenses`.
