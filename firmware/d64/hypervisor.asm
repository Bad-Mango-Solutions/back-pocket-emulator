; PocketCore D64 hypervisor firmware.
; Spec: specs/framework/PocketCore D64 Hypervisor Firmware.md
; Instruction set: specs/framework/PocketCore D64 Instruction Set.md
;
; The payload origin is 0x00001000 (firmware spec section 2). The first 64
; payload bytes are the host vector table. Firmware code begins at 0x00001040.

.CPU "D64"

; Firmware spec section 1: host vector table entries, in order.
; Reset, IRQ, NMI, Exit, Fault, Privilege, Timer, HostService.
.QUAD ResetHandler
.QUAD UnexpectedHandler
.QUAD UnexpectedHandler
.QUAD ExitHandler
.QUAD FaultHandler
.QUAD UnexpectedHandler
.QUAD TimerHandler
.QUAD HostServiceHandler

; Firmware spec section 1, boot sequence. Reset loads PC from vector 0 and
; does not push a frame (instruction-set section 3).
ResetHandler:
        ; Step 1. Check the header copy at 0x00000040. A mismatch takes the
        ; Fault path with FSC = 1 and FAR equal to the header-copy address.
        MOVI64  R4, #$40
        LD64    R0, [R4]
        MOVI64  R1, #$3157463436444350      ; ASCII "PCD64FW1", little-endian
        CMP     R0, R1
        BNE     HeaderFault
        LD16    R0, [R4+$8]                 ; format version
        CMPI    R0, #1
        BNE     HeaderFault
        LD8     R0, [R4+$C]                 ; initial mode, 0 = D64
        CMPI    R0, #0
        BNE     HeaderFault
        LD64    R0, [R4+$10]                ; load address
        MOVI64  R1, #$1000
        CMP     R0, R1
        BNE     HeaderFault

        ; Step 2. Confirm SP is 0x000C0000. Boot writes SP with a general
        ; register instruction if the runtime value differs.
        MOVI64  R0, #$C0000
        CMP     SP, R0
        BEQ     SpReady
        MOV     SP, R0
SpReady:

        ; Step 3. Write VBAR to 0x00000000 if the stored value differs.
        ; The live vector table is already filled by the loader.
        RDSYS   R0, VBAR
        CMPI    R0, #0
        BEQ     VbarReady
        MOVI32  R1, #0
        WRSYS   VBAR, R1
VbarReady:

        ; Step 4. Zero the partition-table header and every partition-table
        ; entry, then write header version 1, live count 0, and lowest free
        ; index 1 (firmware spec sections 2 and 4).
        MOVI64  R4, #$C0000
        MOVI32  R5, #$1010
        CALL    ZeroRange
        MOVI64  R4, #$C0000
        MOVI32  R0, #1
        ST16    R0, [R4]
        MOVI32  R0, #0
        ST16    R0, [R4+$2]
        MOVI32  R0, #1
        ST16    R0, [R4+$4]

        ; Step 5. Zero timer state. No timer is armed (firmware spec section 2).
        MOVI64  R4, #$83410
        MOVI32  R5, #256
        CALL    ZeroRange

        ; Step 6. Call service 12 operation 5 QueryCatalog. A failure takes
        ; the Fault path with FSC = 1 (firmware spec sections 1 and 7).
        MOVI32  R0, #12
        MOVI32  R1, #5
        HVCALL
        BCS     CatalogFault

        ; Step 7. Write the ready flag at 0x00000080 to 1.
        MOVI64  R4, #$80
        MOVI32  R0, #1
        ST64    R0, [R4]

        ; Step 8. Call service 12 operation 0 ReportReady. The host treats
        ; the firmware as ready only when this call returns success.
        MOVI32  R0, #12
        MOVI32  R1, #0
        HVCALL
        BCS     CatalogFault

        ; Step 9. Idle in HALT. A timer or host request wakes firmware through
        ; its vector. IRET continues at the instruction after HALT, and this
        ; loop executes HALT again (instruction-set section 3, firmware spec
        ; section 5).
IdleLoop:
        HALT
        B       IdleLoop

HeaderFault:
        MOVI64  R0, #$40
        WRSYS   FAR, R0
        MOVI32  R1, #1
        WRSYS   FSC, R1
        B       FaultHandler

CatalogFault:
        MOVI32  R0, #0
        WRSYS   FAR, R0
        MOVI32  R1, #1
        WRSYS   FSC, R1
        B       FaultHandler

; Firmware spec section 9. Record FAR and FSC in boot scratch, then call
; service 12 ReportHostFailure. That call is terminal.
FaultHandler:
        RDSYS   R2, FAR
        RDSYS   R3, FSC
        MOVI64  R4, #$508
        ST64    R2, [R4]
        ST64    R3, [R4+$8]
        MOVI32  R0, #12
        MOVI32  R1, #7
        HVCALL
        HALT

; Firmware spec section 1. IRQ, NMI and Privilege have no Milestone 1 source.
; The handler reads ReadEvent, treats the entry as FSC = 6, and follows
; section 9.
UnexpectedHandler:
        MOVI32  R0, #12
        MOVI32  R1, #4
        HVCALL
        MOVI32  R0, #6
        WRSYS   FSC, R0
        B       FaultHandler

; Firmware spec section 6. Milestone 1B starts no partitions, so the Exit
; dispatcher records the event and returns. Partition exit handlers belong
; to later stories.
ExitHandler:
        MOVI32  R0, #12
        MOVI32  R1, #4
        HVCALL
        IRET

; Firmware spec section 5. No timer is armed at boot. The stub reads the
; event and returns so the idle loop can HALT again.
TimerHandler:
        MOVI32  R0, #12
        MOVI32  R1, #4
        HVCALL
        IRET

; Firmware spec section 5. Unsupported host requests are rejected: the
; handler reads the event and returns without creating or starting a
; partition. The D64 host never creates a partition on its own.
HostServiceHandler:
        MOVI32  R0, #12
        MOVI32  R1, #4
        HVCALL
        IRET

; Zero R5 bytes at R4. The count is a multiple of 8. FILL is not yet
; implemented on CpuD64, so boot uses ST64.
ZeroRange:
        CMPI    R5, #0
        BEQ     ZeroRangeDone
        MOVI32  R0, #0
        ST64    R0, [R4]
        ADDI    R4, #8
        SUBI    R5, #8
        B       ZeroRange
ZeroRangeDone:
        RET
