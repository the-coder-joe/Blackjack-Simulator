#include "blackjack.h"

#include <inttypes.h>
#include <stdio.h>

int main(void)
{
    const uint32_t version = blackjack_abi_version();
    if (version != 2) {
        fprintf(stderr, "Expected simulation ABI 2, received %" PRIu32 "\n", version);
        return 1;
    }
    return 0;
}
