# Bibi PBA – UEFI-Anwendung (x86_64, gnu-efi)
#   make            -> build/BibiPBA.efi und build/bootmgfw-test.efi
#   make test       -> Host-Unit-Tests (Krypto, Parser, Tastatur)
#   make preview    -> Host-Vorschau der Bildschirme als PPM in build/
#   make dist       -> build/BibiPBA.efi nach dist/ kopieren + SHA256SUMS
#   make fonts      -> src/font_data.h neu erzeugen (python3-pil + DejaVu-Fonts)

EFIINC ?= /usr/include/efi
EFILIB ?= /usr/lib
CC     ?= gcc
OBJCOPY ?= objcopy

EFI_CFLAGS = -I$(EFIINC) -I$(EFIINC)/x86_64 -I$(EFIINC)/protocol \
             -std=gnu11 -O2 -Wall -Wextra -Wno-unused-parameter \
             -fpic -fshort-wchar -fno-stack-protector -fno-strict-aliasing -ffreestanding \
             -mno-red-zone -maccumulate-outgoing-args -DGNU_EFI_USE_MS_ABI -DEFI_FUNCTION_WRAPPER
EFI_LDFLAGS = -nostdlib -znocombreloc -T $(EFILIB)/elf_x86_64_efi.lds -shared -Bsymbolic -L$(EFILIB) \
              $(EFILIB)/crt0-efi-x86_64.o
EFI_LIBS = -lefi -lgnuefi $(shell $(CC) -print-libgcc-file-name)

PBA_SRC = src/main.c src/crypto.c src/users.c src/keymap.c src/gfx.c src/ui.c src/libc.c
PBA_OBJ = $(patsubst src/%.c,build/efi/%.o,$(PBA_SRC))

all: build/BibiPBA.efi build/bootmgfw-test.efi

build/efi/%.o: src/%.c src/*.h
	@mkdir -p build/efi
	$(CC) $(EFI_CFLAGS) -c $< -o $@

build/efi/testapp.o: tests/testapp.c src/tcg2.h
	@mkdir -p build/efi
	$(CC) $(EFI_CFLAGS) -Isrc -c $< -o $@

build/BibiPBA.so: $(PBA_OBJ)
	ld $(EFI_LDFLAGS) $(PBA_OBJ) -o $@ $(EFI_LIBS)

build/bootmgfw-test.so: build/efi/testapp.o build/efi/libc.o
	ld $(EFI_LDFLAGS) $^ -o $@ $(EFI_LIBS)

build/%.efi: build/%.so
	$(OBJCOPY) -j .text -j .sdata -j .data -j .dynamic -j .dynsym -j .rel -j .rela -j .rel.* -j .rela.* -j .reloc \
	    --target efi-app-x86_64 --subsystem=10 $< $@

build/test_host: tests/test_host.c src/crypto.c src/users.c src/keymap.c src/*.h
	@mkdir -p build
	$(CC) -O2 -Wall -Wextra -o $@ tests/test_host.c src/crypto.c src/users.c src/keymap.c

build/preview: tests/preview.c src/ui.c src/gfx.c src/users.c src/crypto.c src/*.h
	@mkdir -p build
	$(CC) -O2 -Wall -Wextra -o $@ tests/preview.c src/ui.c src/gfx.c src/users.c src/crypto.c

test: build/test_host
	python3 tests/mkusers.py build/test-users.dat --iterations 60000 "y.hack:Yannick Hack:Geheim!Üß2026"
	./build/test_host build/test-users.dat 'AD\y.hack' 'Geheim!Üß2026'

preview: build/preview
	./build/preview build

fonts:
	python3 tools/genfont.py

dist: build/BibiPBA.efi
	cp build/BibiPBA.efi dist/BibiPBA.efi
	cd dist && sha256sum BibiPBA.efi > SHA256SUMS

clean:
	rm -rf build

.PHONY: all test preview fonts dist clean
