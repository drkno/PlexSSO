class Cookie {
    constructor(name, value) {
        this._name = name;
        this._value = value;
    }

    getName() {
        return this._name;
    }

    getValue() {
        return this._value;
    }

    static getCookiesForString(str) {
        if (!str) {
            return [];
        }
        return str.split(/; */).filter(Boolean).map(c => {
            const [ name, value = "" ] = c.split(/=(.*)$/, 2);
            let decoded = value;
            try {
                decoded = decodeURIComponent(value);
            } catch {
                // Sibling subdomains may set cookies with unescaped '%' characters; ignore decode errors
            }
            return new Cookie(name, decoded);
        });
    }
}

export default Cookie;
