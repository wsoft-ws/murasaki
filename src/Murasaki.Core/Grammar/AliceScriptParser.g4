// AliceScript 構文文法 (murasaki)
// Losetta の手書きパーサーが受理する構文を、ANTLR4 の文脈自由文法として再定義したものです。
parser grammar AliceScriptParser;

options { tokenVocab = AliceScriptLexer; }

// ===================================================================
// プログラム
// ===================================================================

program
    : statement* EOF
    ;

// 文字列補間などで、式を単独で解析する場合の開始規則
standaloneExpression
    : expression EOF
    ;

// 文の終端。ブロックの閉じ括弧・ファイル終端の直前では省略できます
// (字句解析の後、'}' とファイル終端の直前に仮想的な ';' が挿入されます)。
eos
    : SEMI
    ;

block
    : LBRACE statement* RBRACE
    ;

// ===================================================================
// 文
// ===================================================================

statement
    : block                                                              # blockStatement
    | SEMI                                                               # emptyStatement
    | functionDeclaration                                                # functionStatement
    | classDeclaration                                                   # classStatement
    | enumDeclaration                                                    # enumStatement
    | namespaceDeclaration                                               # namespaceStatement
    | variableDeclaration eos                                            # variableStatement
    | PUBLIC? USING qualifiedName eos                                    # usingStatement
    | IF LPAREN expression RPAREN statement elifClause* (ELSE statement)? # ifStatement
    | WHILE LPAREN expression RPAREN statement                           # whileStatement
    | DO statement WHILE LPAREN expression RPAREN eos                    # doWhileStatement
    | (FOREACH | FOR) LPAREN (VAR | CONST | typeName)? identifier (IN | COLON) expression RPAREN statement # foreachStatement
    | FOR LPAREN forInit? SEMI expression? SEMI forUpdate? SEMI? RPAREN statement # forStatement
    | SWITCH LPAREN expression RPAREN LBRACE switchSection* SEMI? RBRACE # switchStatement
    | TRY block catchClause* finallyClause?                              # tryStatement
    | RETURN expression? eos                                             # returnStatement
    | BREAK eos                                                          # breakStatement
    | CONTINUE eos                                                       # continueStatement
    | THROW LPAREN expression COMMA expression RPAREN eos                # throwWithCodeStatement
    | THROW expression eos                                               # throwStatement
    | expression eos                                                     # expressionStatement
    | identifier argument (COMMA argument)* eos                          # commandStatement
    ;

elifClause
    : ELIF LPAREN expression RPAREN statement
    ;

forInit
    : variableDeclaration
    | expressionList
    ;

forUpdate
    : expressionList
    ;

expressionList
    : expression (COMMA expression)*
    ;

switchSection
    : switchLabel+ statement*
    ;

switchLabel
    : CASE expression COLON
    | DEFAULT COLON
    ;

catchClause
    : CATCH (LPAREN identifier RPAREN)? (WHEN LPAREN expression RPAREN)? block
    ;

finallyClause
    : FINALLY block
    ;

// ===================================================================
// 宣言
// ===================================================================

variableDeclaration
    : declarationModifier* (VAR | CONST typeName? | typeName) variableDeclarator (COMMA variableDeclarator)*
    ;

variableDeclarator
    : identifier (ASSIGN expression)?
    ;

declarationModifier
    : PUBLIC | PRIVATE | PROTECTED | READONLY
    ;

functionDeclaration
    : functionModifier* functionHead identifier LPAREN parameterList? RPAREN contractClause* block
    ;

// 'function' キーワード・戻り値の型はどちらも省略できます (例: number function f(), function number f(), f())
functionHead
    : FUNCTION typeName?
    | typeName FUNCTION?
    |
    ;

functionModifier
    : PUBLIC | PRIVATE | PROTECTED | VIRTUAL | OVERRIDE | COMMAND | EXTONLY | READONLY
    ;

contractClause
    : REQUIRES LPAREN expression RPAREN
    | ENSURES LPAREN expression RPAREN
    ;

parameterList
    : parameter (COMMA parameter)*
    ;

parameter
    : parameterModifier* typeReference? identifier (ASSIGN expression)?
    ;

parameterModifier
    : REF | PARAMS | THIS
    ;

classDeclaration
    : declarationModifier* CLASS identifier (COLON qualifiedName (COMMA qualifiedName)*)? LBRACE classMember* RBRACE
    ;

classMember
    : functionDeclaration                       # classMethod
    | variableDeclaration eos                   # classField
    | identifier (ASSIGN expression)? eos       # classImplicitField
    | SEMI                                      # classEmpty
    ;

enumDeclaration
    : declarationModifier* ENUM identifier enumBody
    ;

enumBody
    : LBRACE (enumMember (COMMA enumMember)* COMMA?)? SEMI? RBRACE
    ;

enumMember
    : identifier (ASSIGN expression)?
    ;

namespaceDeclaration
    : NAMESPACE qualifiedName (block | eos)
    ;

// ===================================================================
// 型
// ===================================================================

typeName
    : primitiveType QUESTION?
    ;

primitiveType
    : T_STRING | T_NUMBER | T_ARRAY | T_BYTES | T_OBJECT | T_BOOL | T_VARIABLE | T_VOID | ENUM | DELEGATE
    ;

typeReference
    : typeName
    | qualifiedName QUESTION?
    ;

qualifiedName
    : identifier (DOT memberName)*
    ;

// is / as 演算子の右辺
typeTest
    : typeReference
    | NULL
    ;

// ===================================================================
// 式 (上にあるものほど優先順位が高い)
// ===================================================================

expression
    : primary                                                          # primaryExpression
    | expression DOT memberName                                        # memberAccessExpression
    | expression NULL_DOT memberName                                   # nullConditionalMemberExpression
    | expression LPAREN argumentList? RPAREN                           # callExpression
    | expression LBRACK CARET? expression RBRACK                       # indexExpression
    | expression op=(INC | DEC)                                        # postfixExpression
    | <assoc=right> expression POW expression                          # powerExpression
    | op=(INC | DEC | PLUS | MINUS | BANG | TILDE) expression           # unaryExpression
    | expression op=(STAR | SLASH | PERCENT) expression                # multiplicativeExpression
    | expression op=(PLUS | MINUS) expression                          # additiveExpression
    | expression op=(SHL | SHR) expression                             # shiftExpression
    | expression op=(LT | GT | LE | GE) expression                     # relationalExpression
    | expression IS NOT? typeTest                                      # isExpression
    | expression AS typeTest                                           # asExpression
    | expression op=(EQ | NEQ | STRICT_EQ | STRICT_NEQ) expression     # equalityExpression
    | expression AMP expression                                        # bitAndExpression
    | expression CARET expression                                      # bitXorExpression
    | expression PIPE expression                                       # bitOrExpression
    | expression AND expression                                        # logicalAndExpression
    | expression OR expression                                         # logicalOrExpression
    | <assoc=right> expression NULL_COALESCE expression                # nullCoalescingExpression
    | <assoc=right> expression QUESTION expression COLON expression    # conditionalExpression
    | <assoc=right> expression assignmentOperator expression           # assignmentExpression
    | lambdaExpression                                                 # lambda
    ;

assignmentOperator
    : ASSIGN | ADD_ASSIGN | SUB_ASSIGN | MUL_ASSIGN | DIV_ASSIGN | MOD_ASSIGN
    | AND_ASSIGN | OR_ASSIGN | XOR_ASSIGN | POW_ASSIGN | SHL_ASSIGN | SHR_ASSIGN | NULL_ASSIGN
    ;

primary
    : literal                                                          # literalPrimary
    | identifier                                                       # identifierPrimary
    | THIS                                                             # thisPrimary
    | RETURN                                                           # returnValuePrimary
    | primitiveType                                                    # typePrimary
    | LPAREN expression RPAREN                                         # parenthesizedPrimary
    | LBRACK (arrayElement (COMMA arrayElement)* COMMA?)? RBRACK        # arrayPrimary
    | NEW qualifiedName (LPAREN argumentList? RPAREN)?                 # newPrimary
    | DELEGATE (LPAREN parameterList? RPAREN)? block                   # delegatePrimary
    | ENUM enumBody                                                    # enumPrimary
    ;

lambdaExpression
    : lambdaParameters ARROW (block | expression)
    ;

lambdaParameters
    : LPAREN parameterList? RPAREN
    | identifier
    ;

arrayElement
    : expression COLON expression          # keyedElement
    | SPREAD expression                    # spreadElement
    | expression                           # plainElement
    ;

argumentList
    : argument (COMMA argument)*
    ;

argument
    : identifier COLON expression          # namedArgument
    | REF expression                       # refArgument
    | SPREAD expression                    # spreadArgument
    | expression                           # positionalArgument
    ;

literal
    : NUMBER
    | HEX_NUMBER
    | OCT_NUMBER
    | BIN_NUMBER
    | STRING
    | INTERP_STRING
    | UTF8_STRING
    | VERBATIM_STRING
    | TRUE
    | FALSE
    | NULL
    ;

// 文脈キーワードは識別子としても使用できます
identifier
    : IDENTIFIER
    | WHEN | REQUIRES | ENSURES | NOT | COMMAND | EXTONLY | VIRTUAL | OVERRIDE
    ;

// メンバー名にはキーワードも使用できます (例: x.Type, Alice.Math, e.string)
memberName
    : identifier
    | T_STRING | T_NUMBER | T_ARRAY | T_BYTES | T_OBJECT | T_BOOL | T_VARIABLE | T_VOID
    | VAR | CONST | READONLY | PUBLIC | PRIVATE | PROTECTED | FUNCTION | CLASS | ENUM | NEW
    | RETURN | BREAK | CONTINUE | IF | ELIF | ELSE | WHILE | DO | FOR | FOREACH | IN | SWITCH
    | CASE | DEFAULT | TRY | CATCH | FINALLY | THROW | USING | NAMESPACE | DELEGATE | IS | AS
    | THIS | REF | PARAMS | TRUE | FALSE | NULL
    ;
