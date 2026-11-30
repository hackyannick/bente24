/* Bibi PBA – minimale Definition des EFI_TCG2_PROTOCOL (TCG EFI Protocol Specification, Rev. 00.13) */
#ifndef BIBI_TCG2_H
#define BIBI_TCG2_H
#include <efi.h>

#define EFI_TCG2_PROTOCOL_GUID \
    { 0x607f766c, 0x7455, 0x42be, { 0x93, 0x0b, 0xe4, 0xd7, 0x6d, 0xb2, 0x72, 0x0f } }

#define EFI_TCG2_EVENT_HEADER_VERSION 1
#define EV_IPL 0x0000000D

#pragma pack(push, 1)
typedef struct {
    UINT32 HeaderSize;
    UINT16 HeaderVersion;
    UINT32 PCRIndex;
    UINT32 EventType;
} EFI_TCG2_EVENT_HEADER;

typedef struct {
    UINT32 Size;
    EFI_TCG2_EVENT_HEADER Header;
    UINT8 Event[1];
} EFI_TCG2_EVENT;
#pragma pack(pop)

struct _EFI_TCG2_PROTOCOL;

typedef EFI_STATUS (EFIAPI *EFI_TCG2_HASH_LOG_EXTEND_EVENT)(struct _EFI_TCG2_PROTOCOL *This, UINT64 Flags,
    EFI_PHYSICAL_ADDRESS DataToHash, UINT64 DataToHashLen, EFI_TCG2_EVENT *EfiTcgEvent);
typedef EFI_STATUS (EFIAPI *EFI_TCG2_SUBMIT_COMMAND)(struct _EFI_TCG2_PROTOCOL *This,
    UINT32 InputParameterBlockSize, UINT8 *InputParameterBlock,
    UINT32 OutputParameterBlockSize, UINT8 *OutputParameterBlock);
typedef EFI_STATUS (EFIAPI *EFI_TCG2_GENERIC)(void);

typedef struct _EFI_TCG2_PROTOCOL {
    EFI_TCG2_GENERIC GetCapability;
    EFI_TCG2_GENERIC GetEventLog;
    EFI_TCG2_HASH_LOG_EXTEND_EVENT HashLogExtendEvent;
    EFI_TCG2_SUBMIT_COMMAND SubmitCommand;
    EFI_TCG2_GENERIC GetActivePcrBanks;
    EFI_TCG2_GENERIC SetActivePcrBanks;
    EFI_TCG2_GENERIC GetResultOfSetActivePcrBanks;
} EFI_TCG2_PROTOCOL;
#endif
