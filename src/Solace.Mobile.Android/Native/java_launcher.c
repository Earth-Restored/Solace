#include <dlfcn.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <limits.h>

typedef int (*JLI_Launch_func)(
    int argc, char **argv,
    int jargc, const char **jargv,
    int appclassc, const char **appclassv,
    const char *fullversion,
    const char *dotversion,
    const char *pname,
    const char *lname,
    int javaargs,
    int cpwildcard,
    int javaw,
    int ergo);

int main(int argc, char **argv) {
    const char *java_home = getenv("JAVA_HOME");
    if (!java_home || !java_home[0]) {
        fprintf(stderr, "libjava_launcher.so: JAVA_HOME environment variable is not set.\n");
        return 1;
    }

    char jli_path[PATH_MAX];
    int written = snprintf(jli_path, sizeof(jli_path), "%s/lib/libjli.so", java_home);
    if (written <= 0 || (size_t)written >= sizeof(jli_path)) {
        fprintf(stderr, "libjava_launcher.so: JAVA_HOME path is too long.\n");
        return 1;
    }

    void *libjli = dlopen(jli_path, RTLD_NOW | RTLD_GLOBAL);
    if (!libjli) {
        // Fallback to lib/jli/libjli.so (older/alternate JRE layouts)
        snprintf(jli_path, sizeof(jli_path), "%s/lib/jli/libjli.so", java_home);
        libjli = dlopen(jli_path, RTLD_NOW | RTLD_GLOBAL);
    }

    if (!libjli) {
        fprintf(stderr, "libjava_launcher.so: dlopen('%s') failed: %s\n", jli_path, dlerror());
        return 1;
    }

    JLI_Launch_func jli_launch = (JLI_Launch_func)dlsym(libjli, "JLI_Launch");
    if (!jli_launch) {
        fprintf(stderr, "libjava_launcher.so: dlsym('JLI_Launch') failed: %s\n", dlerror());
        return 1;
    }

    return jli_launch(
        argc, argv,
        0, NULL,
        0, NULL,
        "21",
        "21",
        "java",
        "java",
        0,
        1,
        0,
        0);
}
