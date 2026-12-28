; A 512-byte boot sector that prints a line to the serial port about once a second.
bits 16
org 0x7c00

    cli
    xor ax, ax
    mov ds, ax
    mov ss, ax
    mov sp, 0x7c00
    cld
    sti

again:
    mov si, message
next:
    lodsb
    test al, al
    jz pause
    mov bl, al
wait_ready:
    mov dx, 0x3fd          ; line status register of the first serial port
    in al, dx
    test al, 0x20          ; ready for another byte?
    jz wait_ready
    mov dx, 0x3f8          ; data register
    mov al, bl
    out dx, al
    jmp next

pause:
    mov ah, 0x86           ; BIOS wait, CX:DX microseconds
    mov cx, 0x000f
    mov dx, 0x4240         ; 0x000f4240 = 1,000,000
    int 0x15
    jmp again

message db "hello from the guest", 13, 10, 0

times 510 - ($ - $$) db 0
dw 0xaa55                  ; marks the disk as bootable
