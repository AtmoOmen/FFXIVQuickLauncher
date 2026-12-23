#include <errno.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <wchar.h>
#include <windows.h>
#include <bcrypt.h>

#define XD3_MAIN 1
#define main xdelta3_embedded_main
#include "../vendor/xdelta3/xdelta3.c"
#undef main

#define XDELTA_BRIDGE_SOURCE_BLOCK_SIZE (1U << 20)
#define XDELTA_BRIDGE_MD5_SIZE 16
#define XDELTA_BRIDGE_OUTPUT_BUFFER_SIZE (4U << 20)
#define XDELTA_BRIDGE_JOURNAL_BUFFER_SIZE (1U << 20)
#define XDELTA_BRIDGE_MIN_IN_PLACE_FILE_SIZE (1ULL << 20)
#define XDELTA_BRIDGE_MAX_IN_PLACE_CHANGED_BYTES (256ULL << 20)
#define XDELTA_BRIDGE_FREE_SPACE_RESERVE (16ULL << 20)

#define XDELTA_JOURNAL_MAGIC_PENDING 0x504C414E524A4458ULL
#define XDELTA_JOURNAL_MAGIC_READY   0x314C414E524A4458ULL
#define XDELTA_JOURNAL_SUFFIX        L".xdjournal.tmp"

#define XDELTA_FLAG_ALLOW_IN_PLACE (1U << 0)
#define XDELTA_FLAG_COMPUTE_MD5 (1U << 1)

typedef struct {
    uint32_t used_in_place;
    uint32_t reserved;
    uint64_t total_target_bytes;
    uint64_t skipped_bytes;
    uint64_t written_bytes;
    uint32_t total_windows;
    uint32_t modified_windows;
} xdelta_apply_stats;

typedef void (*xdelta_progress_callback)(uint64_t processed, uint64_t total, void* user_data);

static __declspec(thread) char xdelta_bridge_last_error_buffer[256];

typedef struct {
    HANDLE handle;
    uint8_t* block;
    xoff_t file_size;
    xoff_t cached_blkno;
    int cached_valid;
} xdelta_bridge_source_context;

typedef struct {
    BCRYPT_ALG_HANDLE alg;
    BCRYPT_HASH_HANDLE hash;
    PUCHAR object;
} xdelta_bridge_md5;

typedef struct {
    uint8_t type1;
    uint8_t size1;
    uint8_t mode1;
    uint8_t type2;
    uint8_t size2;
    uint8_t mode2;
} xdelta_bridge_instruction;

typedef struct {
    const uint8_t* data;
    uint64_t size;
    uint64_t position;
} xdelta_bridge_cursor;

typedef struct {
    HANDLE         handle;
    HANDLE         mapping;
    const uint8_t* mapped_view;
    xoff_t         file_size;
    uint8_t*       block;
    xoff_t         cached_blkno;
    int            cached_valid;
} xdelta_bridge_source_reader;

typedef struct {
    uint64_t magic;
    uint64_t orig_size;
    uint64_t target_size;
    uint64_t record_count;
} xdelta_journal_header;

typedef struct {
    uint64_t offset;
    uint64_t length;
} xdelta_journal_record_header;

typedef struct {
    xoff_t offset;
    uint32_t length;
    uint8_t* data;
} xdelta_bridge_change;

typedef struct {
    xdelta_bridge_change* items;
    uint32_t count;
    uint32_t capacity;
} xdelta_bridge_change_list;

#define XDELTA_INSTR_NOOP 0
#define XDELTA_INSTR_ADD 1
#define XDELTA_INSTR_RUN 2
#define XDELTA_INSTR_COPY 3

#define XDELTA_RESULT_FALLBACK (-1)
#define XDELTA_RESULT_CHECKSUM (-2)

static xdelta_bridge_instruction xdelta_bridge_code_table[256];
static INIT_ONCE xdelta_bridge_code_table_once = INIT_ONCE_STATIC_INIT;

static int xdelta_bridge_getblk(xd3_stream* stream, xd3_source* source, xoff_t blkno);

static void set_last_error_message(const char* message)
{
    if (message == NULL) {
        xdelta_bridge_last_error_buffer[0] = '\0';
        return;
    }

    strncpy_s(xdelta_bridge_last_error_buffer, sizeof(xdelta_bridge_last_error_buffer), message, _TRUNCATE);
}

static wchar_t* utf8_to_wide(const char* value)
{
    int length;
    wchar_t* wide;

    if (value == NULL) {
        return NULL;
    }

    length = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, value, -1, NULL, 0);
    if (length <= 0) {
        return NULL;
    }

    wide = (wchar_t*)malloc((size_t)length * sizeof(wchar_t));
    if (wide == NULL) {
        return NULL;
    }

    if (MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, value, -1, wide, length) <= 0) {
        free(wide);
        return NULL;
    }

    return wide;
}

static int get_file_size64(HANDLE handle, xoff_t* size)
{
    LARGE_INTEGER file_size;

    if (!GetFileSizeEx(handle, &file_size) || file_size.QuadPart < 0) {
        return EIO;
    }

    *size = (xoff_t)file_size.QuadPart;
    return 0;
}

static int write_all(HANDLE handle, const uint8_t* data, size_t size)
{
    size_t written_total = 0;

    while (written_total < size) {
        DWORD chunk = (DWORD)xd3_min(size - written_total, (size_t)0x40000000U);
        DWORD written = 0;

        if (!WriteFile(handle, data + written_total, chunk, &written, NULL)) {
            return EIO;
        }

        if (written == 0) {
            return EIO;
        }

        written_total += written;
    }

    return 0;
}

static int read_at(HANDLE handle, xoff_t offset, uint8_t* data, size_t size)
{
    LARGE_INTEGER position;
    size_t read_total = 0;

    if (size == 0) {
        return 0;
    }

    position.QuadPart = (LONGLONG)offset;

    if (!SetFilePointerEx(handle, position, NULL, FILE_BEGIN)) {
        return EIO;
    }

    while (read_total < size) {
        DWORD chunk = (DWORD)xd3_min(size - read_total, (size_t)0x40000000U);
        DWORD read = 0;

        if (!ReadFile(handle, data + read_total, chunk, &read, NULL)) {
            return EIO;
        }

        if (read == 0) {
            return EIO;
        }

        read_total += read;
    }

    return 0;
}

static int seek_end_of_file(HANDLE handle, xoff_t size)
{
    LARGE_INTEGER position;

    position.QuadPart = (LONGLONG)size;

    if (!SetFilePointerEx(handle, position, NULL, FILE_BEGIN)) {
        return EIO;
    }

    return SetEndOfFile(handle) ? 0 : EIO;
}

static void clear_readonly_attribute(const wchar_t* path)
{
    DWORD attrs;

    if (path == NULL) {
        return;
    }

    attrs = GetFileAttributesW(path);
    if (attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_READONLY) != 0) {
        SetFileAttributesW(path, attrs & ~FILE_ATTRIBUTE_READONLY);
    }
}

static void source_reader_init(xdelta_bridge_source_reader* reader, HANDLE handle, xoff_t file_size)
{
    memset(reader, 0, sizeof(*reader));
    reader->handle = handle;
    reader->file_size = file_size;

    if (handle != INVALID_HANDLE_VALUE && file_size > 0) {
        HANDLE mapping = CreateFileMappingW(handle, NULL, PAGE_READONLY, 0, 0, NULL);

        if (mapping != NULL) {
            const uint8_t* view = (const uint8_t*)MapViewOfFile(mapping, FILE_MAP_READ, 0, 0, 0);

            if (view != NULL) {
                reader->mapping = mapping;
                reader->mapped_view = view;
            } else {
                CloseHandle(mapping);
            }
        }
    }
}

static void source_reader_destroy(xdelta_bridge_source_reader* reader)
{
    if (reader->mapped_view != NULL) {
        UnmapViewOfFile(reader->mapped_view);
        reader->mapped_view = NULL;
    }

    if (reader->mapping != NULL) {
        CloseHandle(reader->mapping);
        reader->mapping = NULL;
    }

    if (reader->block != NULL) {
        free(reader->block);
        reader->block = NULL;
    }

    reader->cached_valid = 0;
}

static int source_reader_read(xdelta_bridge_source_reader* reader, xoff_t offset, uint8_t* dst, size_t size)
{
    size_t remaining = size;
    size_t dst_offset = 0;
    xoff_t cur_offset = offset;

    if (size == 0) {
        return 0;
    }

    if (reader->mapped_view != NULL) {
        memcpy(dst, reader->mapped_view + (size_t)offset, size);
        return 0;
    }

    if (reader->block == NULL) {
        reader->block = (uint8_t*)malloc(XDELTA_BRIDGE_SOURCE_BLOCK_SIZE);
        if (reader->block == NULL) {
            return EIO;
        }
    }

    while (remaining > 0) {
        xoff_t blkno = cur_offset / (xoff_t)XDELTA_BRIDGE_SOURCE_BLOCK_SIZE;
        size_t in_block = (size_t)(cur_offset % (xoff_t)XDELTA_BRIDGE_SOURCE_BLOCK_SIZE);
        xoff_t blk_start = blkno * (xoff_t)XDELTA_BRIDGE_SOURCE_BLOCK_SIZE;
        xoff_t blk_avail = reader->file_size - blk_start;
        size_t blk_len = (size_t)(blk_avail > (xoff_t)XDELTA_BRIDGE_SOURCE_BLOCK_SIZE ? XDELTA_BRIDGE_SOURCE_BLOCK_SIZE : blk_avail);
        size_t chunk;

        if (!reader->cached_valid || reader->cached_blkno != blkno) {
            if (read_at(reader->handle, blk_start, reader->block, blk_len) != 0) {
                return EIO;
            }

            reader->cached_blkno = blkno;
            reader->cached_valid = 1;
        }

        if (in_block >= blk_len) {
            return EIO;
        }

        chunk = xd3_min(remaining, blk_len - in_block);
        memcpy(dst + dst_offset, reader->block + in_block, chunk);
        dst_offset += chunk;
        cur_offset += (xoff_t)chunk;
        remaining -= chunk;
    }

    return 0;
}

static wchar_t* build_journal_path(const wchar_t* target_path_wide)
{
    size_t base_len = wcslen(target_path_wide);
    size_t suffix_len = wcslen(XDELTA_JOURNAL_SUFFIX);
    wchar_t* journal_path = (wchar_t*)malloc((base_len + suffix_len + 1) * sizeof(wchar_t));

    if (journal_path == NULL) {
        return NULL;
    }

    memcpy(journal_path, target_path_wide, base_len * sizeof(wchar_t));
    memcpy(journal_path + base_len, XDELTA_JOURNAL_SUFFIX, (suffix_len + 1) * sizeof(wchar_t));
    return journal_path;
}

static int read_exact(HANDLE handle, uint8_t* data, size_t size)
{
    size_t read_total = 0;

    while (read_total < size) {
        DWORD chunk = (DWORD)xd3_min(size - read_total, (size_t)0x40000000U);
        DWORD read = 0;

        if (!ReadFile(handle, data + read_total, chunk, &read, NULL) || read == 0) {
            return EIO;
        }

        read_total += read;
    }

    return 0;
}

static int recover_journal_if_present(const wchar_t* target_path_wide)
{
    wchar_t* journal_path;
    HANDLE journal_handle = INVALID_HANDLE_VALUE;
    HANDLE target_handle = INVALID_HANDLE_VALUE;
    xdelta_journal_header header;
    uint8_t* buffer = NULL;
    uint64_t index;
    int result = 0;

    journal_path = build_journal_path(target_path_wide);
    if (journal_path == NULL) {
        return EIO;
    }

    if (GetFileAttributesW(journal_path) == INVALID_FILE_ATTRIBUTES) {
        free(journal_path);
        return 0;
    }

    journal_handle = CreateFileW(journal_path, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL | FILE_FLAG_SEQUENTIAL_SCAN, NULL);
    if (journal_handle == INVALID_HANDLE_VALUE) {
        free(journal_path);
        return EIO;
    }

    memset(&header, 0, sizeof(header));
    if (read_exact(journal_handle, (uint8_t*)&header, sizeof(header)) != 0 || header.magic != XDELTA_JOURNAL_MAGIC_READY) {
        CloseHandle(journal_handle);
        DeleteFileW(journal_path);
        free(journal_path);
        return 0;
    }

    clear_readonly_attribute(target_path_wide);

    target_handle = CreateFileW(target_path_wide, GENERIC_READ | GENERIC_WRITE, 0, NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    if (target_handle == INVALID_HANDLE_VALUE) {
        result = EIO;
        goto cleanup;
    }

    buffer = (uint8_t*)malloc(XDELTA_BRIDGE_JOURNAL_BUFFER_SIZE);
    if (buffer == NULL) {
        result = EIO;
        goto cleanup;
    }

    for (index = 0; index < header.record_count; index++) {
        xdelta_journal_record_header rec;
        LARGE_INTEGER position;
        uint64_t remaining;

        if (read_exact(journal_handle, (uint8_t*)&rec, sizeof(rec)) != 0) {
            result = EIO;
            goto cleanup;
        }

        position.QuadPart = (LONGLONG)rec.offset;
        if (!SetFilePointerEx(target_handle, position, NULL, FILE_BEGIN)) {
            result = EIO;
            goto cleanup;
        }

        remaining = rec.length;
        while (remaining > 0) {
            size_t chunk = (size_t)xd3_min(remaining, (uint64_t)XDELTA_BRIDGE_JOURNAL_BUFFER_SIZE);

            if (read_exact(journal_handle, buffer, chunk) != 0 || write_all(target_handle, buffer, chunk) != 0) {
                result = EIO;
                goto cleanup;
            }

            remaining -= chunk;
        }
    }

    if (seek_end_of_file(target_handle, (xoff_t)header.orig_size) != 0 || !FlushFileBuffers(target_handle)) {
        result = EIO;
        goto cleanup;
    }

cleanup:
    free(buffer);

    if (target_handle != INVALID_HANDLE_VALUE) {
        CloseHandle(target_handle);
    }

    if (journal_handle != INVALID_HANDLE_VALUE) {
        CloseHandle(journal_handle);
    }

    if (result == 0) {
        DeleteFileW(journal_path);
    }

    free(journal_path);
    return result;
}

static int write_undo_journal
(
    const wchar_t*                   target_path_wide,
    const wchar_t*                   journal_path_wide,
    xoff_t                           orig_size,
    uint64_t                         target_size,
    const xdelta_bridge_change_list* changes
)
{
    HANDLE target_handle = INVALID_HANDLE_VALUE;
    HANDLE journal_handle = INVALID_HANDLE_VALUE;
    uint8_t* buffer = NULL;
    xdelta_journal_header header;
    uint32_t index;
    uint64_t record_count = 0;
    LARGE_INTEGER zero_pos;
    int result = 0;

    for (index = 0; index < changes->count; index++) {
        if ((uint64_t)changes->items[index].offset < (uint64_t)orig_size && changes->items[index].length > 0) {
            record_count++;
        }
    }

    target_handle = CreateFileW(target_path_wide, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    if (target_handle == INVALID_HANDLE_VALUE) {
        return EIO;
    }

    journal_handle = CreateFileW(journal_path_wide, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL | FILE_FLAG_SEQUENTIAL_SCAN, NULL);
    if (journal_handle == INVALID_HANDLE_VALUE) {
        CloseHandle(target_handle);
        return EIO;
    }

    buffer = (uint8_t*)malloc(XDELTA_BRIDGE_JOURNAL_BUFFER_SIZE);
    if (buffer == NULL) {
        result = EIO;
        goto cleanup;
    }

    header.magic = XDELTA_JOURNAL_MAGIC_PENDING;
    header.orig_size = (uint64_t)orig_size;
    header.target_size = target_size;
    header.record_count = record_count;

    if (write_all(journal_handle, (const uint8_t*)&header, sizeof(header)) != 0) {
        result = EIO;
        goto cleanup;
    }

    for (index = 0; index < changes->count; index++) {
        const xdelta_bridge_change* change = &changes->items[index];
        uint64_t start = (uint64_t)change->offset;
        uint64_t clamped_len;
        uint64_t remaining;
        xoff_t read_pos;
        xdelta_journal_record_header rec;

        if (start >= (uint64_t)orig_size || change->length == 0) {
            continue;
        }

        clamped_len = xd3_min((uint64_t)change->length, (uint64_t)orig_size - start);
        rec.offset = start;
        rec.length = clamped_len;

        if (write_all(journal_handle, (const uint8_t*)&rec, sizeof(rec)) != 0) {
            result = EIO;
            goto cleanup;
        }

        read_pos = (xoff_t)start;
        remaining = clamped_len;

        while (remaining > 0) {
            size_t chunk = (size_t)xd3_min(remaining, (uint64_t)XDELTA_BRIDGE_JOURNAL_BUFFER_SIZE);

            if (read_at(target_handle, read_pos, buffer, chunk) != 0 || write_all(journal_handle, buffer, chunk) != 0) {
                result = EIO;
                goto cleanup;
            }

            read_pos += (xoff_t)chunk;
            remaining -= chunk;
        }
    }

    if (!FlushFileBuffers(journal_handle)) {
        result = EIO;
        goto cleanup;
    }

    zero_pos.QuadPart = 0;
    header.magic = XDELTA_JOURNAL_MAGIC_READY;

    if (!SetFilePointerEx(journal_handle, zero_pos, NULL, FILE_BEGIN) ||
        write_all(journal_handle, (const uint8_t*)&header.magic, sizeof(header.magic)) != 0 ||
        !FlushFileBuffers(journal_handle)) {
        result = EIO;
        goto cleanup;
    }

cleanup:
    free(buffer);

    if (journal_handle != INVALID_HANDLE_VALUE) {
        CloseHandle(journal_handle);
    }

    if (target_handle != INVALID_HANDLE_VALUE) {
        CloseHandle(target_handle);
    }

    if (result != 0) {
        DeleteFileW(journal_path_wide);
    }

    return result;
}

static int check_in_place_disk_space
(
    const wchar_t*                   target_path_wide,
    xoff_t                           source_size,
    uint64_t                         target_size,
    const xdelta_bridge_change_list* changes
)
{
    uint64_t journal_bytes = sizeof(xdelta_journal_header);
    uint64_t growth_bytes = target_size > (uint64_t)source_size ? (target_size - (uint64_t)source_size) : 0;
    uint64_t required_bytes;
    uint32_t index;
    const wchar_t* last_slash;
    const wchar_t* last_backslash;
    const wchar_t* sep;
    wchar_t* dir_path = NULL;
    ULARGE_INTEGER free_bytes;

    for (index = 0; index < changes->count; index++) {
        uint64_t start = (uint64_t)changes->items[index].offset;

        if (start < (uint64_t)source_size && changes->items[index].length > 0) {
            uint64_t clamped = xd3_min((uint64_t)changes->items[index].length, (uint64_t)source_size - start);
            journal_bytes += sizeof(xdelta_journal_record_header) + clamped;
        }
    }

    required_bytes = journal_bytes + growth_bytes + XDELTA_BRIDGE_FREE_SPACE_RESERVE;

    last_slash = wcsrchr(target_path_wide, L'/');
    last_backslash = wcsrchr(target_path_wide, L'\\');
    sep = last_backslash > last_slash ? last_backslash : last_slash;

    if (sep != NULL) {
        size_t dir_len = (size_t)(sep - target_path_wide) + 1;
        dir_path = (wchar_t*)malloc((dir_len + 1) * sizeof(wchar_t));
        if (dir_path == NULL) {
            return EIO;
        }

        memcpy(dir_path, target_path_wide, dir_len * sizeof(wchar_t));
        dir_path[dir_len] = L'\0';
    }

    free_bytes.QuadPart = 0;
    if (GetDiskFreeSpaceExW(dir_path != NULL ? dir_path : target_path_wide, &free_bytes, NULL, NULL)) {
        free(dir_path);

        if (free_bytes.QuadPart < required_bytes) {
            set_last_error_message("insufficient disk space for in-place patch");
            return ENOSPC;
        }

        return 0;
    }

    free(dir_path);
    return 0;
}

static void xdelta_bridge_md5_end(xdelta_bridge_md5* ctx)
{
    if (ctx->hash != NULL) {
        BCryptDestroyHash(ctx->hash);
        ctx->hash = NULL;
    }

    if (ctx->object != NULL) {
        free(ctx->object);
        ctx->object = NULL;
    }

    if (ctx->alg != NULL) {
        BCryptCloseAlgorithmProvider(ctx->alg, 0);
        ctx->alg = NULL;
    }
}

static int xdelta_bridge_md5_begin(xdelta_bridge_md5* ctx)
{
    DWORD object_length = 0;
    DWORD written = 0;

    memset(ctx, 0, sizeof(*ctx));

    if (BCryptOpenAlgorithmProvider(&ctx->alg, BCRYPT_MD5_ALGORITHM, NULL, 0) != 0) {
        return EIO;
    }

    if (BCryptGetProperty(ctx->alg, BCRYPT_OBJECT_LENGTH, (PUCHAR)&object_length, sizeof(object_length), &written, 0) != 0) {
        goto fail;
    }

    ctx->object = (PUCHAR)malloc(object_length);
    if (ctx->object == NULL) {
        goto fail;
    }

    if (BCryptCreateHash(ctx->alg, &ctx->hash, ctx->object, object_length, NULL, 0, 0) != 0) {
        goto fail;
    }

    return 0;

fail:
    xdelta_bridge_md5_end(ctx);
    return EIO;
}

static int xdelta_bridge_md5_update(xdelta_bridge_md5* ctx, const uint8_t* data, size_t size)
{
    if (size == 0) {
        return 0;
    }

    return BCryptHashData(ctx->hash, (PUCHAR)data, (ULONG)size, 0) == 0 ? 0 : EIO;
}

static int xdelta_bridge_md5_finish(xdelta_bridge_md5* ctx, uint8_t* digest_out)
{
    int ret = BCryptFinishHash(ctx->hash, digest_out, XDELTA_BRIDGE_MD5_SIZE, 0) == 0 ? 0 : EIO;

    xdelta_bridge_md5_end(ctx);
    return ret;
}

static void build_code_table(void)
{
    int index = 0;
    int mode;
    int size;
    int added;
    int copied;

    memset(xdelta_bridge_code_table, 0, sizeof(xdelta_bridge_code_table));

    xdelta_bridge_code_table[index].type1 = XDELTA_INSTR_RUN;
    xdelta_bridge_code_table[index].size1 = 0;
    index++;

    for (size = 0; size < 18; size++) {
        xdelta_bridge_code_table[index].type1 = XDELTA_INSTR_ADD;
        xdelta_bridge_code_table[index].size1 = (uint8_t)size;
        index++;
    }

    for (mode = 0; mode < 9; mode++) {
        xdelta_bridge_code_table[index].type1 = XDELTA_INSTR_COPY;
        xdelta_bridge_code_table[index].size1 = 0;
        xdelta_bridge_code_table[index].mode1 = (uint8_t)mode;
        index++;

        for (size = 4; size < 19; size++) {
            xdelta_bridge_code_table[index].type1 = XDELTA_INSTR_COPY;
            xdelta_bridge_code_table[index].size1 = (uint8_t)size;
            xdelta_bridge_code_table[index].mode1 = (uint8_t)mode;
            index++;
        }
    }

    for (mode = 0; mode < 6; mode++) {
        for (added = 1; added < 5; added++) {
            for (copied = 4; copied < 7; copied++) {
                xdelta_bridge_code_table[index].type1 = XDELTA_INSTR_ADD;
                xdelta_bridge_code_table[index].size1 = (uint8_t)added;
                xdelta_bridge_code_table[index].type2 = XDELTA_INSTR_COPY;
                xdelta_bridge_code_table[index].size2 = (uint8_t)copied;
                xdelta_bridge_code_table[index].mode2 = (uint8_t)mode;
                index++;
            }
        }
    }

    for (mode = 6; mode < 9; mode++) {
        for (added = 1; added < 5; added++) {
            xdelta_bridge_code_table[index].type1 = XDELTA_INSTR_ADD;
            xdelta_bridge_code_table[index].size1 = (uint8_t)added;
            xdelta_bridge_code_table[index].type2 = XDELTA_INSTR_COPY;
            xdelta_bridge_code_table[index].size2 = 4;
            xdelta_bridge_code_table[index].mode2 = (uint8_t)mode;
            index++;
        }
    }

    for (mode = 0; mode < 9; mode++) {
        xdelta_bridge_code_table[index].type1 = XDELTA_INSTR_COPY;
        xdelta_bridge_code_table[index].size1 = 4;
        xdelta_bridge_code_table[index].mode1 = (uint8_t)mode;
        xdelta_bridge_code_table[index].type2 = XDELTA_INSTR_ADD;
        xdelta_bridge_code_table[index].size2 = 1;
        index++;
    }
}

static BOOL CALLBACK init_code_table_once(PINIT_ONCE once, PVOID parameter, PVOID* context)
{
    (void)once;
    (void)parameter;
    (void)context;

    build_code_table();
    return TRUE;
}

static const xdelta_bridge_instruction* get_code_table(void)
{
    InitOnceExecuteOnce(&xdelta_bridge_code_table_once, init_code_table_once, NULL, NULL);
    return xdelta_bridge_code_table;
}

static int cursor_read_byte(xdelta_bridge_cursor* cursor, uint8_t* out)
{
    if (cursor->position >= cursor->size) {
        return XD3_INVALID_INPUT;
    }

    *out = cursor->data[cursor->position++];
    return 0;
}

static int cursor_read_varint(xdelta_bridge_cursor* cursor, uint64_t* out)
{
    uint64_t value = 0;
    int count = 0;

    for (;;) {
        uint8_t byte;

        if (count++ >= 10) {
            return XD3_INVALID_INPUT;
        }

        if (cursor_read_byte(cursor, &byte) != 0) {
            return XD3_INVALID_INPUT;
        }

        if (value > (UINT64_MAX >> 7)) {
            return XD3_INVALID_INPUT;
        }

        value = (value << 7) | (uint64_t)(byte & 0x7F);

        if ((byte & 0x80) == 0) {
            break;
        }
    }

    *out = value;
    return 0;
}

static int decode_address(xdelta_bridge_cursor* cursor, uint64_t here, uint8_t mode, uint64_t* near_cache, uint64_t* same_cache, int* near_index, uint64_t* out)
{
    uint64_t delta;

    if (mode == 0) {
        if (cursor_read_varint(cursor, out) != 0) {
            return XD3_INVALID_INPUT;
        }
    } else if (mode == 1) {
        if (cursor_read_varint(cursor, &delta) != 0) {
            return XD3_INVALID_INPUT;
        }

        if (delta > here) {
            return XD3_INVALID_INPUT;
        }

        *out = here - delta;
    } else if (mode < 6) {
        if (cursor_read_varint(cursor, &delta) != 0) {
            return XD3_INVALID_INPUT;
        }

        *out = near_cache[mode - 2] + delta;
    } else {
        uint8_t byte;

        if (mode > 8) {
            return XD3_INVALID_INPUT;
        }

        if (cursor_read_byte(cursor, &byte) != 0) {
            return XD3_INVALID_INPUT;
        }

        *out = same_cache[(uint64_t)(mode - 6) * 256 + byte];
    }

    near_cache[*near_index] = *out;
    *near_index = (*near_index + 1) & 3;
    same_cache[*out % (3 * 256)] = *out;

    return 0;
}

static int is_single_copy_identity_window
(
    const uint8_t* inst_section,
    uint64_t       inst_length,
    const uint8_t* addr_section,
    uint64_t       addr_length,
    uint8_t        win_indicator,
    uint64_t       data_length,
    xoff_t         src_pos,
    xoff_t         src_size,
    xoff_t         dst_offset,
    xoff_t         target_size
)
{
    const xdelta_bridge_instruction* table;
    const xdelta_bridge_instruction* entry;
    xdelta_bridge_cursor inst_cursor;
    xdelta_bridge_cursor addr_cursor;
    uint64_t copy_size;
    uint64_t copy_addr;

    if ((win_indicator & VCD_SOURCE) == 0 ||
        data_length != 0 ||
        src_size != target_size ||
        src_pos != dst_offset ||
        inst_length == 0 ||
        addr_length == 0) {
        return 0;
    }

    table = get_code_table();
    entry = &table[inst_section[0]];

    if (entry->type1 != XDELTA_INSTR_COPY || entry->type2 != XDELTA_INSTR_NOOP || entry->mode1 != 0) {
        return 0;
    }

    inst_cursor.data = inst_section;
    inst_cursor.size = inst_length;
    inst_cursor.position = 1;

    if (entry->size1 != 0) {
        copy_size = entry->size1;
    } else {
        if (cursor_read_varint(&inst_cursor, &copy_size) != 0) {
            return 0;
        }
    }

    if (inst_cursor.position != inst_length || copy_size != (uint64_t)target_size) {
        return 0;
    }

    addr_cursor.data = addr_section;
    addr_cursor.size = addr_length;
    addr_cursor.position = 0;

    if (cursor_read_varint(&addr_cursor, &copy_addr) != 0) {
        return 0;
    }

    return addr_cursor.position == addr_length && copy_addr == 0;
}

static int decode_window
(
    const uint8_t*               data_section,
    uint64_t                     data_length,
    const uint8_t*               inst_section,
    uint64_t                     inst_length,
    const uint8_t*               addr_section,
    uint64_t                     addr_length,
    uint8_t                      win_indicator,
    xoff_t                       src_pos,
    xoff_t                       src_size,
    xoff_t                       source_size,
    xoff_t                       dst_offset,
    xdelta_bridge_source_reader* source_reader,
    uint8_t*                     out,
    xoff_t                       target_size,
    int*                         is_identity
)
{
    xdelta_bridge_cursor data_cursor;
    xdelta_bridge_cursor inst_cursor;
    xdelta_bridge_cursor addr_cursor;
    const xdelta_bridge_instruction* table;
    uint64_t near_cache[4];
    uint64_t same_cache[3 * 256];
    int near_index = 0;
    xoff_t produced = 0;
    int identity;

    table = get_code_table();

    memset(near_cache, 0, sizeof(near_cache));
    memset(same_cache, 0, sizeof(same_cache));

    data_cursor.data = data_section;
    data_cursor.size = data_length;
    data_cursor.position = 0;

    inst_cursor.data = inst_section;
    inst_cursor.size = inst_length;
    inst_cursor.position = 0;

    addr_cursor.data = addr_section;
    addr_cursor.size = addr_length;
    addr_cursor.position = 0;

    identity = (win_indicator & VCD_SOURCE) != 0;

    while (inst_cursor.position < inst_cursor.size) {
        uint8_t code;
        const xdelta_bridge_instruction* entry;
        int slot;

        if (cursor_read_byte(&inst_cursor, &code) != 0) {
            return XD3_INVALID_INPUT;
        }

        entry = &table[code];

        for (slot = 0; slot < 2; slot++) {
            uint8_t type;
            uint8_t mode;
            uint64_t size;

            if (slot == 0) {
                type = entry->type1;
                mode = entry->mode1;
                size = entry->size1;
            } else {
                type = entry->type2;
                mode = entry->mode2;
                size = entry->size2;
            }

            if (type == XDELTA_INSTR_NOOP) {
                continue;
            }

            if (size == 0) {
                if (cursor_read_varint(&inst_cursor, &size) != 0) {
                    return XD3_INVALID_INPUT;
                }
            }

            if (produced > target_size || size > (uint64_t)(target_size - produced)) {
                return XD3_INVALID_INPUT;
            }

            if (type == XDELTA_INSTR_ADD) {
                identity = 0;

                if (size > data_length - data_cursor.position) {
                    return XD3_INVALID_INPUT;
                }

                if (out != NULL) {
                    memcpy(out + produced, data_section + data_cursor.position, (size_t)size);
                }

                data_cursor.position += size;
            } else if (type == XDELTA_INSTR_RUN) {
                identity = 0;

                if (data_cursor.position >= data_length) {
                    return XD3_INVALID_INPUT;
                }

                if (out != NULL) {
                    memset(out + produced, data_section[data_cursor.position], (size_t)size);
                }

                data_cursor.position++;
            } else if (type == XDELTA_INSTR_COPY) {
                uint64_t address;
                uint64_t here = (uint64_t)(src_size + produced);

                if (decode_address(&addr_cursor, here, mode, near_cache, same_cache, &near_index, &address) != 0) {
                    return XD3_INVALID_INPUT;
                }

                if (address < (uint64_t)src_size) {
                    uint64_t src_part;
                    uint64_t tgt_part;
                    xoff_t absolute_source;

                    if ((win_indicator & VCD_SOURCE) == 0) {
                        return XD3_UNIMPLEMENTED;
                    }

                    src_part = xd3_min(size, (uint64_t)src_size - address);
                    tgt_part = size - src_part;

                    if ((uint64_t)src_pos > (uint64_t)source_size ||
                        address > (uint64_t)source_size - (uint64_t)src_pos ||
                        src_part > (uint64_t)source_size - (uint64_t)src_pos - address) {
                        return XD3_INVALID_INPUT;
                    }

                    absolute_source = src_pos + (xoff_t)address;

                    if (tgt_part > 0 || absolute_source != dst_offset + produced) {
                        identity = 0;
                    }

                    if (out != NULL) {
                        if (source_reader_read(source_reader, absolute_source, out + produced, (size_t)src_part) != 0) {
                            return EIO;
                        }

                        if (tgt_part > 0) {
                            uint64_t i;

                            for (i = 0; i < tgt_part; i++) {
                                out[produced + src_part + i] = out[i];
                            }
                        }
                    }
                } else {
                    uint64_t window_offset = address - (uint64_t)src_size;

                    identity = 0;

                    if (window_offset >= (uint64_t)produced) {
                        return XD3_INVALID_INPUT;
                    }

                    if (out != NULL) {
                        if (window_offset + size <= (uint64_t)produced) {
                            memcpy(out + produced, out + window_offset, (size_t)size);
                        } else {
                            uint64_t i;

                            for (i = 0; i < size; i++) {
                                out[produced + i] = out[window_offset + i];
                            }
                        }
                    }
                }
            } else {
                return XD3_INVALID_INPUT;
            }

            produced += (xoff_t)size;
        }
    }

    if (produced != target_size) {
        return XD3_INVALID_INPUT;
    }

    if (data_cursor.position != data_length) {
        return XD3_INVALID_INPUT;
    }

    if (addr_cursor.position != addr_length) {
        return XD3_INVALID_INPUT;
    }

    *is_identity = identity;
    return 0;
}

static void free_change_list(xdelta_bridge_change_list* list)
{
    uint32_t index;

    for (index = 0; index < list->count; index++) {
        free(list->items[index].data);
    }

    free(list->items);

    list->items = NULL;
    list->count = 0;
    list->capacity = 0;
}

static int append_change(xdelta_bridge_change_list* list, xoff_t offset, uint32_t length, uint8_t* data)
{
    if (list->count == list->capacity) {
        uint32_t capacity = list->capacity == 0 ? 8 : list->capacity * 2;
        xdelta_bridge_change* items = (xdelta_bridge_change*)realloc(list->items, (size_t)capacity * sizeof(xdelta_bridge_change));

        if (items == NULL) {
            return EIO;
        }

        list->items = items;
        list->capacity = capacity;
    }

    list->items[list->count].offset = offset;
    list->items[list->count].length = length;
    list->items[list->count].data = data;
    list->count++;

    return 0;
}

static int analyze_in_place
(
    const uint8_t*               delta_data,
    size_t                       delta_size,
    xdelta_bridge_source_reader* source_reader,
    xdelta_bridge_change_list*   changes,
    xdelta_apply_stats*          stats
)
{
    xdelta_bridge_cursor cursor;
    uint8_t header_indicator;
    xoff_t dst_offset = 0;
    xoff_t source_size = source_reader->file_size;

    cursor.data = delta_data;
    cursor.size = delta_size;
    cursor.position = 0;

    if (delta_size < 5 || delta_data[0] != 0xD6 || delta_data[1] != 0xC3 || delta_data[2] != 0xC4) {
        return XD3_INVALID_INPUT;
    }

    cursor.position = 4;

    if (cursor_read_byte(&cursor, &header_indicator) != 0) {
        return XD3_INVALID_INPUT;
    }

    if ((header_indicator & (VCD_SECONDARY | VCD_CODETABLE)) != 0) {
        return XD3_UNIMPLEMENTED;
    }

    if ((header_indicator & VCD_APPHEADER) != 0) {
        uint64_t application_length;

        if (cursor_read_varint(&cursor, &application_length) != 0) {
            return XD3_INVALID_INPUT;
        }

        if (application_length > cursor.size - cursor.position) {
            return XD3_INVALID_INPUT;
        }

        cursor.position += application_length;
    }

    while (cursor.position < cursor.size) {
        uint8_t win_indicator;
        uint64_t src_size = 0;
        uint64_t src_pos = 0;
        uint64_t delta_length;
        uint64_t target_size;
        uint8_t delta_indicator;
        uint64_t data_length;
        uint64_t inst_length;
        uint64_t addr_length;
        uint64_t adler32_value = 0;
        int has_adler32 = 0;
        uint64_t window_end;
        const uint8_t* data_section;
        const uint8_t* inst_section;
        const uint8_t* addr_section;
        int is_identity = 0;
        int ret;

        if (cursor_read_byte(&cursor, &win_indicator) != 0) {
            return XD3_INVALID_INPUT;
        }

        if ((win_indicator & VCD_TARGET) != 0) {
            return XD3_UNIMPLEMENTED;
        }

        if ((win_indicator & VCD_SOURCE) != 0) {
            if (cursor_read_varint(&cursor, &src_size) != 0) {
                return XD3_INVALID_INPUT;
            }

            if (cursor_read_varint(&cursor, &src_pos) != 0) {
                return XD3_INVALID_INPUT;
            }
        }

        if (cursor_read_varint(&cursor, &delta_length) != 0) {
            return XD3_INVALID_INPUT;
        }

        if (delta_length > cursor.size - cursor.position) {
            return XD3_INVALID_INPUT;
        }

        window_end = cursor.position + delta_length;

        if (cursor_read_varint(&cursor, &target_size) != 0) {
            return XD3_INVALID_INPUT;
        }

        if (cursor_read_byte(&cursor, &delta_indicator) != 0) {
            return XD3_INVALID_INPUT;
        }

        if (delta_indicator != 0) {
            return XD3_UNIMPLEMENTED;
        }

        if (cursor_read_varint(&cursor, &data_length) != 0) {
            return XD3_INVALID_INPUT;
        }

        if (cursor_read_varint(&cursor, &inst_length) != 0) {
            return XD3_INVALID_INPUT;
        }

        if (cursor_read_varint(&cursor, &addr_length) != 0) {
            return XD3_INVALID_INPUT;
        }

        if ((win_indicator & VCD_ADLER32) != 0) {
            if (window_end - cursor.position < 4) {
                return XD3_INVALID_INPUT;
            }

            adler32_value = ((uint64_t)delta_data[cursor.position] << 24) | ((uint64_t)delta_data[cursor.position + 1] << 16) | ((uint64_t)delta_data[cursor.position + 2] << 8) | (uint64_t)delta_data[cursor.position + 3];
            cursor.position += 4;
            has_adler32 = 1;
        }

        if (data_length + inst_length + addr_length != window_end - cursor.position) {
            return XD3_INVALID_INPUT;
        }

        data_section = delta_data + cursor.position;
        inst_section = data_section + data_length;
        addr_section = inst_section + inst_length;

        if (target_size > (uint64_t)0xFFFFFFFFULL) {
            return XD3_UNIMPLEMENTED;
        }

        if (is_single_copy_identity_window
            (
                inst_section,
                inst_length,
                addr_section,
                addr_length,
                win_indicator,
                data_length,
                (xoff_t)src_pos,
                (xoff_t)src_size,
                dst_offset,
                (xoff_t)target_size
            )) {
            is_identity = 1;
        } else {
            ret = decode_window
            (
                data_section,
                data_length,
                inst_section,
                inst_length,
                addr_section,
                addr_length,
                win_indicator,
                (xoff_t)src_pos,
                (xoff_t)src_size,
                source_size,
                dst_offset,
                source_reader,
                NULL,
                (xoff_t)target_size,
                &is_identity
            );

            if (ret != 0) {
                return ret;
            }
        }

        stats->total_windows++;

        if (!is_identity) {
            uint8_t* buffer = (uint8_t*)malloc((size_t)target_size == 0 ? 1 : (size_t)target_size);

            if (buffer == NULL) {
                return EIO;
            }

            ret = decode_window
            (
                data_section,
                data_length,
                inst_section,
                inst_length,
                addr_section,
                addr_length,
                win_indicator,
                (xoff_t)src_pos,
                (xoff_t)src_size,
                source_size,
                dst_offset,
                source_reader,
                buffer,
                (xoff_t)target_size,
                &is_identity
            );

            if (ret != 0) {
                free(buffer);
                return ret;
            }

            if (has_adler32) {
                uint64_t actual = (uint64_t)adler32(1L, buffer, (usize_t)target_size);

                if (actual != adler32_value) {
                    free(buffer);
                    set_last_error_message("VCDIFF window checksum mismatch");
                    return XDELTA_RESULT_CHECKSUM;
                }
            }

            if (append_change(changes, dst_offset, (uint32_t)target_size, buffer) != 0) {
                free(buffer);
                return EIO;
            }

            stats->modified_windows++;
            stats->written_bytes += target_size;
            stats->total_target_bytes += target_size;
            dst_offset += (xoff_t)target_size;

            if (stats->written_bytes > XDELTA_BRIDGE_MAX_IN_PLACE_CHANGED_BYTES) {
                return XDELTA_RESULT_FALLBACK;
            }
        } else {
            stats->skipped_bytes += target_size;
            stats->total_target_bytes += target_size;
            dst_offset += (xoff_t)target_size;
        }

        cursor.position = window_end;
    }

    if (stats->total_target_bytes == 0) {
        return XD3_INVALID_INPUT;
    }

    if (stats->written_bytes * 2 >= stats->total_target_bytes) {
        return XDELTA_RESULT_FALLBACK;
    }

    stats->used_in_place = 1;
    return 0;
}

static int apply_changes(HANDLE handle, xoff_t source_size, xoff_t final_size, const xdelta_bridge_change_list* changes, uint64_t written_total, xdelta_progress_callback progress_cb, void* user_data)
{
    uint32_t index;
    uint64_t processed = 0;

    if (final_size > source_size && seek_end_of_file(handle, final_size) != 0) {
        return EIO;
    }

    for (index = 0; index < changes->count; index++) {
        const xdelta_bridge_change* change = &changes->items[index];
        LARGE_INTEGER position;

        position.QuadPart = (LONGLONG)change->offset;

        if (!SetFilePointerEx(handle, position, NULL, FILE_BEGIN)) {
            return EIO;
        }

        if (write_all(handle, change->data, change->length) != 0) {
            return EIO;
        }

        processed += change->length;

        if (progress_cb != NULL) {
            progress_cb(processed, written_total, user_data);
        }
    }

    if (seek_end_of_file(handle, final_size) != 0) {
        return EIO;
    }

    return FlushFileBuffers(handle) ? 0 : EIO;
}

static int decode_delta_memory_to_file
(
    xdelta_bridge_source_context* source_context,
    const uint8_t*               delta_data,
    size_t                       delta_size,
    HANDLE                       target_handle,
    xdelta_bridge_md5*           md5,
    xdelta_progress_callback     progress_cb,
    void*                        user_data,
    uint64_t                     progress_total
)
{
    xd3_stream stream;
    xd3_config config;
    xd3_source source;
    size_t input_position = 0;
    uint8_t* output_buffer = NULL;
    size_t output_used = 0;
    uint64_t output_total = 0;
    int ret;

    memset(&stream, 0, sizeof(stream));
    memset(&config, 0, sizeof(config));
    memset(&source, 0, sizeof(source));

    output_buffer = (uint8_t*)malloc(XDELTA_BRIDGE_OUTPUT_BUFFER_SIZE);

    if (output_buffer == NULL) {
        return EIO;
    }

    config.getblk = xdelta_bridge_getblk;
    config.opaque = source_context;

    ret = xd3_config_stream(&stream, &config);

    if (ret != 0) {
        set_last_error_message(stream.msg);
        free(output_buffer);
        return ret;
    }

    source.blksize = XDELTA_BRIDGE_SOURCE_BLOCK_SIZE;
    source.max_winsize = source_context->file_size > 0 ? source_context->file_size : (xoff_t)XDELTA_BRIDGE_SOURCE_BLOCK_SIZE;

    ret = xd3_set_source_and_size(&stream, &source, source_context->file_size);

    if (ret != 0) {
        xd3_free_stream(&stream);
        set_last_error_message(stream.msg);
        free(output_buffer);
        return ret;
    }

    stream.flags |= XD3_FLUSH;

    if (md5 != NULL) {
        stream.flags |= XD3_ADLER32_NOVER;
    }

    if (delta_size > 0) {
        size_t initial_chunk = (size_t)xd3_min((size_t)stream.winsize, delta_size);
        xd3_avail_input(&stream, delta_data, (usize_t)initial_chunk);
        input_position = initial_chunk;
    }

    for (;;) {
        switch ((ret = xd3_decode_input(&stream))) {
        case XD3_INPUT: {
            size_t chunk_size = (size_t)xd3_min((size_t)stream.winsize, delta_size - input_position);

            if (chunk_size == 0) {
                ret = xd3_close_stream(&stream);
                goto done;
            }

            xd3_avail_input(&stream, delta_data + input_position, (usize_t)chunk_size);
            input_position += chunk_size;
            continue;
        }
        case XD3_OUTPUT: {
            size_t remaining = (size_t)stream.avail_out;
            size_t produced = 0;

            while (remaining > 0) {
                size_t room = XDELTA_BRIDGE_OUTPUT_BUFFER_SIZE - output_used;
                size_t chunk = xd3_min(room, remaining);

                memcpy(output_buffer + output_used, stream.next_out + produced, chunk);
                output_used += chunk;
                produced += chunk;
                remaining -= chunk;

                if (output_used == XDELTA_BRIDGE_OUTPUT_BUFFER_SIZE) {
                    if (write_all(target_handle, output_buffer, output_used) != 0) {
                        ret = EIO;
                        goto done;
                    }

                    if (md5 != NULL && xdelta_bridge_md5_update(md5, output_buffer, output_used) != 0) {
                        ret = EIO;
                        goto done;
                    }

                    output_total += output_used;
                    output_used = 0;

                    if (progress_cb != NULL) {
                        progress_cb(output_total, progress_total, user_data);
                    }
                }
            }

            xd3_consume_output(&stream);
            continue;
        }
        case XD3_GOTHEADER:
        case XD3_WINSTART:
        case XD3_WINFINISH:
        case XD3_GETSRCBLK:
            continue;
        case XD3_INTERNAL:
        case XD3_TOOFARBACK:
        case XD3_INVALID_INPUT:
        case XD3_UNIMPLEMENTED:
        case XD3_INVALID:
            set_last_error_message(stream.msg);
            goto done;
        case 0:
            ret = XD3_INTERNAL;
            set_last_error_message("invalid return: 0");
            goto done;
        default:
            set_last_error_message(stream.msg);
            goto done;
        }
    }

done:
    if (ret == 0 && output_used > 0) {
        if (write_all(target_handle, output_buffer, output_used) != 0) {
            ret = EIO;
        } else if (md5 != NULL && xdelta_bridge_md5_update(md5, output_buffer, output_used) != 0) {
            ret = EIO;
        } else {
            output_total += output_used;

            if (progress_cb != NULL) {
                progress_cb(output_total, progress_total, user_data);
            }
        }
    }

    xd3_free_stream(&stream);
    free(output_buffer);
    return ret;
}

static int xdelta_bridge_getblk(xd3_stream* stream, xd3_source* source, xoff_t blkno)
{
    xdelta_bridge_source_context* context = (xdelta_bridge_source_context*)stream->opaque;
    xoff_t offset = blkno * (xoff_t)XDELTA_BRIDGE_SOURCE_BLOCK_SIZE;
    xoff_t remaining;
    size_t length;

    if (offset >= context->file_size) {
        source->onblk = 0;
        source->curblkno = blkno;
        return 0;
    }

    remaining = context->file_size - offset;
    length = (size_t)(remaining > (xoff_t)XDELTA_BRIDGE_SOURCE_BLOCK_SIZE ? XDELTA_BRIDGE_SOURCE_BLOCK_SIZE : remaining);

    if (!context->cached_valid || context->cached_blkno != blkno) {
        if (read_at(context->handle, offset, context->block, length) != 0) {
            set_last_error_message("failed to read source block");
            return EIO;
        }

        context->cached_valid = 1;
        context->cached_blkno = blkno;
    }

    source->onblk = (usize_t)length;
    source->curblk = context->block;
    source->curblkno = blkno;

    return 0;
}

const char* xdelta_bridge_get_last_error(void)
{
    return xdelta_bridge_last_error_buffer[0] == '\0' ? NULL : xdelta_bridge_last_error_buffer;
}

int xdelta_apply_patch_utf8
(
    const char*              source_path,
    const uint8_t*           delta_data,
    size_t                   delta_size,
    const char*              target_path,
    const char*              temp_path,
    int64_t                  expected_size,
    uint32_t                 flags,
    xdelta_progress_callback progress_cb,
    void*                    user_data,
    uint8_t*                 digest_out,
    xdelta_apply_stats*      stats_out
)
{
    wchar_t* source_path_wide = NULL;
    wchar_t* target_path_wide = NULL;
    wchar_t* temp_path_wide = NULL;
    HANDLE source_handle = INVALID_HANDLE_VALUE;
    HANDLE target_handle = INVALID_HANDLE_VALUE;
    xoff_t source_size = 0;
    xdelta_apply_stats local_stats;
    int allow_in_place;
    int compute_md5;
    int result = 0;

    if (digest_out != NULL) {
        memset(digest_out, 0, XDELTA_BRIDGE_MD5_SIZE);
    }

    if (stats_out == NULL) {
        stats_out = &local_stats;
    }

    memset(stats_out, 0, sizeof(*stats_out));

    set_last_error_message(NULL);

    if (target_path == NULL || temp_path == NULL || delta_data == NULL || delta_size == 0) {
        return EINVAL;
    }

    if (delta_size > 0xFFFFFFFFULL) {
        return EINVAL;
    }

    allow_in_place = (flags & XDELTA_FLAG_ALLOW_IN_PLACE) != 0;
    compute_md5 = (flags & XDELTA_FLAG_COMPUTE_MD5) != 0;

    target_path_wide = utf8_to_wide(target_path);
    temp_path_wide = utf8_to_wide(temp_path);

    if (target_path_wide == NULL || temp_path_wide == NULL) {
        result = EINVAL;
        goto done;
    }

    if (source_path != NULL && source_path[0] != '\0') {
        source_path_wide = utf8_to_wide(source_path);

        if (source_path_wide == NULL) {
            result = EINVAL;
            goto done;
        }
    }

    if (recover_journal_if_present(target_path_wide) != 0) {
        set_last_error_message("failed to recover interrupted in-place patch journal");
        result = EIO;
        goto done;
    }

    if (allow_in_place && !compute_md5 && source_path_wide != NULL && _wcsicmp(source_path_wide, target_path_wide) == 0) {
        xdelta_bridge_change_list changes;

        memset(&changes, 0, sizeof(changes));

        source_handle = CreateFileW
        (
            source_path_wide,
            GENERIC_READ,
            FILE_SHARE_READ,
            NULL,
            OPEN_EXISTING,
            FILE_ATTRIBUTE_NORMAL,
            NULL
        );

        if (source_handle != INVALID_HANDLE_VALUE &&
            get_file_size64(source_handle, &source_size) == 0 &&
            (uint64_t)source_size >= XDELTA_BRIDGE_MIN_IN_PLACE_FILE_SIZE) {
            xdelta_bridge_source_reader source_reader;
            xdelta_apply_stats analysis_stats;
            int analysis;

            memset(&analysis_stats, 0, sizeof(analysis_stats));
            source_reader_init(&source_reader, source_handle, source_size);
            analysis = analyze_in_place(delta_data, delta_size, &source_reader, &changes, &analysis_stats);
            source_reader_destroy(&source_reader);

            CloseHandle(source_handle);
            source_handle = INVALID_HANDLE_VALUE;

            if (analysis == 0) {
                wchar_t* journal_path_wide = NULL;
                int space_check;

                if (changes.count == 0 && analysis_stats.total_target_bytes == (uint64_t)source_size) {
                    *stats_out = analysis_stats;
                    free_change_list(&changes);
                    goto done;
                }

                space_check = check_in_place_disk_space(target_path_wide, source_size, analysis_stats.total_target_bytes, &changes);
                if (space_check != 0) {
                    free_change_list(&changes);
                    result = space_check;
                    goto done;
                }

                journal_path_wide = build_journal_path(target_path_wide);
                if (journal_path_wide != NULL &&
                    write_undo_journal(target_path_wide, journal_path_wide, source_size, analysis_stats.total_target_bytes, &changes) == 0) {
                    clear_readonly_attribute(target_path_wide);

                    source_handle = CreateFileW
                    (
                        target_path_wide,
                        GENERIC_READ | GENERIC_WRITE,
                        0,
                        NULL,
                        OPEN_EXISTING,
                        FILE_ATTRIBUTE_NORMAL,
                        NULL
                    );

                    if (source_handle != INVALID_HANDLE_VALUE) {
                        *stats_out = analysis_stats;
                        result = apply_changes(source_handle, source_size, (xoff_t)analysis_stats.total_target_bytes, &changes, analysis_stats.written_bytes, progress_cb, user_data);

                        CloseHandle(source_handle);
                        source_handle = INVALID_HANDLE_VALUE;

                        if (result == 0) {
                            DeleteFileW(journal_path_wide);
                        } else if (recover_journal_if_present(target_path_wide) == 0) {
                            set_last_error_message("failed to apply in-place windows (rolled back)");
                        } else {
                            set_last_error_message("failed to apply in-place windows and rollback failed");
                        }

                        free(journal_path_wide);
                        free_change_list(&changes);
                        goto done;
                    }

                    DeleteFileW(journal_path_wide);
                }

                free(journal_path_wide);
                free_change_list(&changes);
                memset(stats_out, 0, sizeof(*stats_out));
            } else {
                free_change_list(&changes);

                if (analysis != XDELTA_RESULT_FALLBACK && analysis != XD3_UNIMPLEMENTED && analysis != XD3_INVALID_INPUT && analysis != XD3_TOOFARBACK) {
                    result = analysis;
                    goto done;
                }

                memset(stats_out, 0, sizeof(*stats_out));
            }
        }

        if (source_handle != INVALID_HANDLE_VALUE) {
            CloseHandle(source_handle);
            source_handle = INVALID_HANDLE_VALUE;
        }
    }

    {
        xdelta_bridge_source_context source_context;
        xdelta_bridge_md5 md5;
        int md5_active = 0;
        xoff_t target_size;

        memset(&source_context, 0, sizeof(source_context));

        if (source_path_wide != NULL) {
            source_handle = CreateFileW(source_path_wide, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL | FILE_FLAG_RANDOM_ACCESS, NULL);

            if (source_handle != INVALID_HANDLE_VALUE) {
                if (get_file_size64(source_handle, &source_size) != 0) {
                    result = EIO;
                    goto done;
                }
            }
        }

        source_context.handle = source_handle;
        source_context.file_size = source_size;
        source_context.block = (uint8_t*)malloc(XDELTA_BRIDGE_SOURCE_BLOCK_SIZE);

        if (source_context.block == NULL) {
            result = EIO;
            goto done;
        }

        target_handle = CreateFileW(temp_path_wide, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL | FILE_FLAG_SEQUENTIAL_SCAN, NULL);

        if (target_handle == INVALID_HANDLE_VALUE) {
            free(source_context.block);
            result = EIO;
            goto done;
        }

        if (expected_size > 0) {
            FILE_ALLOCATION_INFO allocation;

            allocation.AllocationSize.QuadPart = expected_size;

            if (!SetFileInformationByHandle(target_handle, FileAllocationInfo, &allocation, sizeof(allocation))) {
                free(source_context.block);
                result = EIO;
                goto done;
            }
        }

        if (compute_md5 && digest_out != NULL) {
            if (xdelta_bridge_md5_begin(&md5) != 0) {
                free(source_context.block);
                result = EIO;
                goto done;
            }

            md5_active = 1;
        }

        result = decode_delta_memory_to_file
        (
            &source_context,
            delta_data,
            delta_size,
            target_handle,
            md5_active ? &md5 : NULL,
            progress_cb,
            user_data,
            expected_size > 0 ? (uint64_t)expected_size : 0
        );

        if (md5_active) {
            if (result == 0) {
                if (xdelta_bridge_md5_finish(&md5, digest_out) != 0) {
                    result = EIO;
                }
            } else {
                xdelta_bridge_md5_end(&md5);
            }
        }

        free(source_context.block);

        if (result == 0 && get_file_size64(target_handle, &target_size) == 0) {
            stats_out->used_in_place = 0;
            stats_out->total_target_bytes = (uint64_t)target_size;
            stats_out->written_bytes = (uint64_t)target_size;
            stats_out->skipped_bytes = 0;
            stats_out->total_windows = 0;
            stats_out->modified_windows = 0;
        }
    }

done:
    if (target_handle != INVALID_HANDLE_VALUE) {
        CloseHandle(target_handle);
    }

    if (source_handle != INVALID_HANDLE_VALUE) {
        CloseHandle(source_handle);
    }

    free(temp_path_wide);
    free(target_path_wide);
    free(source_path_wide);
    return result;
}

int xdelta_decode_file(const char* source_path, const char* delta_path, const char* target_path)
{
    const char* argv[] = {
        "xdelta3",
        "-d",
        "-s",
        source_path,
        delta_path,
        target_path,
    };

    return xdelta3_embedded_main(6, (char**)argv);
}

int xdelta_decode_file_with_delta_memory(const char* source_path, const uint8_t* delta_data, size_t delta_size, const char* target_path, uint8_t* digest_out)
{
    char temp_path[4096];

    if (target_path == NULL) {
        return EINVAL;
    }

    if (strlen(target_path) + 1 >= sizeof(temp_path)) {
        return EINVAL;
    }

    strcpy_s(temp_path, sizeof(temp_path), target_path);

    return xdelta_apply_patch_utf8
    (
        source_path,
        delta_data,
        delta_size,
        target_path,
        temp_path,
        -1,
        XDELTA_FLAG_COMPUTE_MD5,
        NULL,
        NULL,
        digest_out,
        NULL
    );
}
