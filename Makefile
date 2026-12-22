# ============================================================
#  TermLink - build / release entry point
#  Run `make` (or `make help`) for the target list.
#
#  KEEP THIS FILE PURE ASCII. GNU Make on Windows transcodes
#  non-ASCII text read from the makefile, so UTF-8 comments and
#  strings come out as mojibake in `make help`.
#  Check: LC_ALL=C grep -c '[^ -~	]' Makefile    # must be 0
# ============================================================

# --- Windows shell bootstrap (do not remove) -----------------------------
ifeq ($(OS),Windows_NT)
  sp       := $(subst ,, )
  GIT_ROOT := $(patsubst %/cmd,%,$(firstword $(filter %/cmd,$(subst ;, ,$(subst \,/,$(PATH))))))
  ifeq ($(wildcard $(GIT_ROOT)/usr/bin/sh.exe),)
    GIT_ROOT := $(firstword $(foreach d,C:/Program$(sp)Files/Git C:/Program$(sp)Files$(sp)(x86)/Git,\
                  $(if $(wildcard $(d)/usr/bin/sh.exe),$(d))))
  endif
  ifneq ($(GIT_ROOT),)
    PATH_SEP := $(if $(findstring ;,$(PATH)),;,:)
    SHELL    := $(GIT_ROOT)/usr/bin/sh.exe
    export PATH := $(GIT_ROOT)/usr/bin$(PATH_SEP)$(PATH)
  endif
endif

# ============================================================
#  CONFIG
# ============================================================
APP_ID      := TermLink
CSPROJ      := TermLink/TermLink.csproj
RUNTIME     := win-x64

PUBLISH_DIR := publish/$(RUNTIME)
RELEASE_DIR := publish/release

VER := $(strip $(file <VERSION))

PS ?= $(if $(wildcard C:/Program$(sp)Files/PowerShell/7/pwsh.exe),pwsh,powershell)

CONFIG ?= Release
ARGS   ?=
DEV_PORT ?= 15173

# ============================================================
.DEFAULT_GOAL := help

.PHONY: help build run test publish verify release clean webui

help:
	@echo "TermLink - available commands"
	@echo "$(if $(VER),  current version: $(VER),[warn] VERSION file missing)"
	@echo ""
	@echo "  make webui        Build the Vue single-page shell (webui/dist)"
	@echo "  make build        Build webui then the solution ($(CONFIG))"
	@echo "  make run          Start Vite dev server + WPF host (Debug, port $(DEV_PORT))"
	@echo "  make test         Run the xunit suite (TermLink.Tests)"
	@echo "  make publish      Single-file publish -> $(PUBLISH_DIR)/"
	@echo "  make verify       Check VERSION / TermLink.csproj / CHANGELOG agree"
	@echo "  make release      verify, then tag v<VER> and push (starts the CI release)"
	@echo "  make clean        Remove build output"
	@echo ""
	@echo "  CONFIG overrides the build configuration (default: Release)"
	@echo "  DEV_PORT overrides the Vite dev server port (default: $(DEV_PORT))"

webui:
	@cd webui && { [ -d node_modules ] || npm install --no-audit --no-fund; } && npm run build

build: webui
	@dotnet build TermLink.slnx -c $(CONFIG) --nologo

run:
	@$(PS) -NoProfile -ExecutionPolicy Bypass -File scripts/run-dev.ps1 -Port $(DEV_PORT)

test:
	@dotnet test TermLink.Tests/TermLink.Tests.csproj -c $(CONFIG) --nologo

publish: webui
	@$(PS) -NoProfile -ExecutionPolicy Bypass -File scripts/publish.ps1 $(ARGS)
	@echo "[ok] published -> $(PUBLISH_DIR)"

verify:
	@$(PS) -NoProfile -ExecutionPolicy Bypass -File scripts/verify-version.ps1 $(ARGS)

release: verify
	@git diff --quiet && git diff --cached --quiet || { echo "[error] working tree is dirty - commit the version bump first"; exit 1; }
	@git rev-parse -q --verify "refs/tags/v$(VER)" >/dev/null && { echo "[error] tag v$(VER) already exists"; exit 1; } || true
	@git tag -a "v$(VER)" -m "$(APP_ID) v$(VER)"
	@echo "[ok] tagged v$(VER)"
	@git push origin "v$(VER)"
	@echo "[ok] pushed v$(VER) - GitHub Actions is now building the release"

clean:
	@rm -rf TermLink/bin TermLink/obj TermLink.Core/bin TermLink.Core/obj \
		TermLink.Tests/bin TermLink.Tests/obj bin obj "$(PUBLISH_DIR)" \
		TermLink-*.zip webui/dist
	@echo "[ok] cleaned build output"
