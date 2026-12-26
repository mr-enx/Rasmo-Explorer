# Build output

When a task calls for building or delivering the app, use `explorer/build.ps1`. Deliver exactly one application executable at `explorer/dist/RasmoExplorer.exe` and replace that same file on each successful build.

Never create an alternate application executable, a backup copy, or a filename with a suffix such as `no fix`, `fixed`, or a version number. If the build or replacement fails, report the error and keep the same output path for the retry. After a successful build, verify that `RasmoExplorer.exe` is the only application executable in `explorer/dist`. Build tools and runtime helpers are dependencies, not separate app deliverables.
