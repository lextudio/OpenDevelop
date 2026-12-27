// The `dotnet` program that the IDE starts on Android. An application may only run files that were installed with its package, so this
// small program is one of them (libdotnet.so). It hands its folder, arguments and environment to the build process, or for `exec` to the
// design host's or the tests', and copies back what that writes. The protocol is described in Shared/Ide/WorkerProtocol.cs.
// By the name `git-credential-opendevelop` this program is a credential helper of git, which asks the IDE for its sign-in.
// Only the build process always runs. For another one this program asks the IDE at the socket OD_BELL to start it.
// The tests' process first says that it takes the work. While it is busy the others wait; when it ends without having said so, they try the next one.
// `run` is three of these: build the project, ask it for its program, and run that.
#include <errno.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <sys/un.h>
#include <unistd.h>

#ifndef MSG_NOSIGNAL
#define MSG_NOSIGNAL 0 // macOS, where only the tests run
#endif

#define BUILD_SOCKET "OD_BUILD_SOCKET"
#define CREDENTIAL_SOCKET "OD_CREDENTIAL_SOCKET"
#define TEST_SOCKET "OD_TEST_SOCKET"

enum { FAILED = 134, EXIT_CODE = 3 };

extern char **environ;

static void send_all(int s, const void *data, size_t size)
{
	for (const char *p = data; size > 0;) {
		ssize_t n = send(s, p, size, MSG_NOSIGNAL);
		if (n < 0 && errno == EINTR)
			continue;
		if (n <= 0) {
			fprintf(stderr, "dotnet: the process doing the work is gone\n");
			exit(FAILED);
		}
		p += n;
		size -= n;
	}
}

static void send_int(int s, uint32_t value)
{
	send_all(s, &value, sizeof value);
}

static void send_text(int s, const char *text)
{
	uint32_t size = strlen(text);
	send_int(s, size);
	send_all(s, text, size);
}

static void receive(int s, void *data, size_t size)
{
	for (char *p = data; size > 0;) {
		ssize_t n = recv(s, p, size, 0);
		if (n < 0 && errno == EINTR)
			continue;
		if (n <= 0) {
			fprintf(stderr, "dotnet: the process doing the work ended\n");
			exit(FAILED);
		}
		p += n;
		size -= n;
	}
}

static void write_all(int descriptor, const char *data, size_t size)
{
	while (size > 0) {
		ssize_t n = write(descriptor, data, size);
		if (n < 0 && errno == EINTR)
			continue;
		if (n <= 0)
			exit(FAILED);
		data += n;
		size -= n;
	}
}

static int connect_once(const struct sockaddr_un *address)
{
	int s = socket(AF_UNIX, SOCK_STREAM, 0);
	if (connect(s, (const struct sockaddr *)address, sizeof *address) == 0)
		return s;
	close(s);
	return -1;
}

static struct sockaddr_un address_of(const char *path)
{
	struct sockaddr_un address = { .sun_family = AF_UNIX };
	if (!path || strlen(path) >= sizeof address.sun_path) {
		fprintf(stderr, "dotnet: the variable with the socket's path (OD_BUILD_SOCKET, OD_DESIGN_SOCKET, OD_PROGRAM_SOCKET, OD_TEST_SOCKET, OD_CREDENTIAL_SOCKET or OD_BELL) is not set\n");
		exit(FAILED);
	}
	strcpy(address.sun_path, path);
	return address;
}

// Asks the IDE to start a process, unless it runs. Its name is the one of its socket.
static void ring(const char *path)
{
	struct sockaddr_un bell = address_of(getenv("OD_BELL"));
	int s = connect_once(&bell);
	if (s < 0)
		return; // The IDE is ending.
	const char *name = strrchr(path, '/') + 1;
	send_all(s, name, strlen(name));
	close(s);
}

static int connect_to(const char *variable)
{
	struct sockaddr_un address = address_of(getenv(variable));
	int is_test = strcmp(variable, TEST_SOCKET) == 0, runs = strcmp(variable, BUILD_SOCKET) == 0 || strcmp(variable, CREDENTIAL_SOCKET) == 0;
	for (int i = 0; i < 100; i++) { // the process may just be starting
		int s = connect_once(&address);
		if (s >= 0) {
			uint32_t taken;
			if (!is_test || recv(s, &taken, sizeof taken, MSG_WAITALL) == sizeof taken)
				return s;
			close(s);
			i = 0;
		}
		if (!runs)
			ring(address.sun_path);
		usleep(100000);
	}
	fprintf(stderr, "dotnet: no process to do the work: %s\n", strerror(errno));
	exit(FAILED);
}

// Which process does the work. The IDE's unit tests are `exec Tests.dll --server ...`.
static const char *socket_variable(int count, char **arguments)
{
	const char *argument = count > 0 ? arguments[0] : "";
	size_t length = strlen(argument);
	if (strcmp(argument, "exec") == 0)
		return count > 2 && strcmp(arguments[2], "--server") == 0 ? TEST_SOCKET : "OD_DESIGN_SOCKET";
	return length > 4 && strcmp(argument + length - 4, ".dll") == 0 ? "OD_PROGRAM_SOCKET" : BUILD_SOCKET;
}

// Lets a process do the work of `dotnet <arguments>` and returns the exit code. Output goes to `text` if there is one, with room for `size` characters.
static int work_at(const char *variable, int count, char **arguments, char *text, size_t size)
{
	int s = connect_to(variable);
	char folder[4096];
	send_text(s, getcwd(folder, sizeof folder) ? folder : "/");
	send_int(s, count);
	for (int i = 0; i < count; i++)
		send_text(s, arguments[i]);
	int variables = 0;
	while (environ[variables])
		variables++;
	send_int(s, variables);
	for (int i = 0; i < variables; i++)
		send_text(s, environ[i]);

	// This program being killed closes the socket, which cancels the work.
	for (;;) {
		static char data[65536];
		uint32_t head[2]; // the descriptor to write to and the size, or EXIT_CODE and the code
		receive(s, head, sizeof head);
		if (head[0] == EXIT_CODE) {
			close(s);
			return head[1];
		}
		for (uint32_t left = head[1]; left > 0;) {
			uint32_t part = left < sizeof data ? left : sizeof data;
			receive(s, data, part);
			if (text && head[0] == STDOUT_FILENO) {
				size_t length = strlen(text), room = size - 1 - length, taken = part < room ? part : room;
				memcpy(text + length, data, taken);
				text[length + taken] = 0;
			} else
				write_all(head[0], data, part);
			left -= part;
		}
	}
}

static int work(int count, char **arguments, char *text, size_t size)
{
	return work_at(socket_variable(count, arguments), count, arguments, text, size);
}

// dotnet run [--no-build] [--project <file>] [-c <configuration>] [-f <framework>] [--] [arguments of the program]
static int run(int count, char **arguments)
{
	char *project = ".", *configuration = "Debug", *framework = "";
	int build = 1, i = 1;
	for (; i < count; i++) {
		char *name = arguments[i], **value = NULL;
		if (strcmp(name, "--no-build") == 0) {
			build = 0;
			continue;
		}
		if (strcmp(name, "--project") == 0 || strcmp(name, "-p") == 0)
			value = &project;
		else if (strcmp(name, "-c") == 0 || strcmp(name, "--configuration") == 0)
			value = &configuration;
		else if (strcmp(name, "-f") == 0 || strcmp(name, "--framework") == 0)
			value = &framework;
		if (!value) {
			i += strcmp(name, "--") == 0;
			break;
		}
		if (++i == count) {
			fprintf(stderr, "dotnet run: %s needs a value\n", name);
			return 1;
		}
		*value = arguments[i];
	}

	char for_configuration[256], for_framework[256], output[4096] = "";
	int length = snprintf(for_configuration, sizeof for_configuration, "-p:Configuration=%s", configuration);
	int other = snprintf(for_framework, sizeof for_framework, "-p:TargetFramework=%s", framework);
	if (length >= (int)sizeof for_configuration || other >= (int)sizeof for_framework) {
		fprintf(stderr, "dotnet run: the configuration or framework is too long\n");
		return 1;
	}
	int last = *framework ? 6 : 5;
	int code = build ? work(last, (char *[]) { "build", project, "-v:q", "-nologo", for_configuration, for_framework }, NULL, 0) : 0;
	if (code != 0)
		return code;
	code = work(last, (char *[]) { "msbuild", project, "-nologo", "-getProperty:TargetPath", for_configuration, for_framework }, output, sizeof output);
	output[strcspn(output, "\r\n")] = 0;
	size_t size = strlen(output);
	if (code != 0 || size < 4 || strcmp(output + size - 4, ".dll") != 0) {
		fprintf(stderr, "%s\ndotnet run: %s has no single program; one with several frameworks needs --framework\n", output, project);
		return code ? code : 1;
	}
	arguments[i - 1] = output; // in the place of an option, or of "run"
	return work(count - i + 1, arguments + i - 1, NULL, 0);
}

int main(int argc, char **argv)
{
	const char *slash = strrchr(argv[0], '/');
	if (strcmp(slash ? slash + 1 : argv[0], "git-credential-opendevelop") == 0) // git also wants to store and erase, which the IDE does itself.
		return argc > 1 && strcmp(argv[1], "get") == 0 ? work_at(CREDENTIAL_SOCKET, argc - 1, argv + 1, NULL, 0) : 0;
	char pid[16];
	snprintf(pid, sizeof pid, "%d", getpid());
	setenv("OD_DOTNET_PID", pid, 1); // the process that the IDE knows
	return argc > 1 && strcmp(argv[1], "run") == 0 ? run(argc - 1, argv + 1) : work(argc - 1, argv + 1, NULL, 0);
}
