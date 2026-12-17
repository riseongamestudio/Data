#import <Foundation/Foundation.h>
#import <Security/Security.h>
#include <string.h>

// Core local-storage bridge. These exports intentionally do not fall back to
// identifierForVendor or Documents; an unavailable ThisDeviceOnly identity is
// an explicit storage failure.
extern "C" const char *RiseOnDataApplicationSupportPath(void) {
    NSURL *url = [[[NSFileManager defaultManager] URLsForDirectory:NSApplicationSupportDirectory inDomains:NSUserDomainMask] firstObject];
    return strdup(url.path.UTF8String ?: "");
}
extern "C" const char *RiseOnDataThisDeviceOnlyIdentity(void) {
    NSDictionary *query = @{(__bridge id)kSecClass:(__bridge id)kSecClassGenericPassword,
                             (__bridge id)kSecAttrService:@"com.riseon.data.binding",
                             (__bridge id)kSecAttrAccount:@"ThisDeviceOnly",
                             (__bridge id)kSecReturnData:@YES,
                             (__bridge id)kSecReturnAttributes:@YES};
    CFTypeRef value = NULL; OSStatus status = SecItemCopyMatching((__bridge CFDictionaryRef)query, &value);
    NSDictionary *existing = status == errSecSuccess ? (__bridge_transfer NSDictionary *)value : nil;
    NSData *data = existing[(__bridge id)kSecValueData];
    id accessibility = existing[(__bridge id)kSecAttrAccessible];
    if (status == errSecSuccess && ![accessibility isEqual:(__bridge id)kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly]) return NULL;
    if (status == errSecItemNotFound) {
        NSString *uuid = [NSUUID UUID].UUIDString;
        data = [uuid dataUsingEncoding:NSUTF8StringEncoding];
        NSDictionary *item = @{(__bridge id)kSecClass:(__bridge id)kSecClassGenericPassword,
                               (__bridge id)kSecAttrService:@"com.riseon.data.binding",
                               (__bridge id)kSecAttrAccount:@"ThisDeviceOnly",
                               (__bridge id)kSecAttrAccessible:(__bridge id)kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly,
                               (__bridge id)kSecValueData:data};
        status = SecItemAdd((__bridge CFDictionaryRef)item, NULL);
    }
    if (status != errSecSuccess || data.length == 0) return NULL;
    return strdup([[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding].UTF8String ?: "");
}
extern "C" bool RiseOnDataSetBackupExcluded(const char *path, bool excluded) {
    if (path == NULL) return false;
    NSURL *url = [NSURL fileURLWithPath:[NSString stringWithUTF8String:path] isDirectory:YES];
    NSError *error = nil;
    if (![[NSFileManager defaultManager] createDirectoryAtURL:url withIntermediateDirectories:YES attributes:nil error:&error]) return false;
    return [url setResourceValue:@(excluded) forKey:NSURLIsExcludedFromBackupKey error:&error] && error == nil;
}
